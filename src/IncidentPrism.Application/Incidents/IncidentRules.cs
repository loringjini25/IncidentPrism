using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using IncidentPrism.Application.Telemetry;

namespace IncidentPrism.Application.Incidents;

public enum IncidentStatus { Open, Acknowledged, Investigating, Resolved }
public enum IncidentSeverity { Low, Medium, High, Critical }
public enum IncidentOrigin { Manual, Automatic }
public enum RuleCode { Http500 = 1, SqlTimeout, DatabaseConnection, ApplicationLogError }

public sealed record RuleSettings(bool Enabled = true, int Threshold = 3, int WindowSeconds = 300,
    IncidentSeverity Severity = IncidentSeverity.High, int Version = 1);

public sealed class DetectionSettings
{
    public static IReadOnlyList<RuleCode> SeqRules { get; } = [RuleCode.Http500, RuleCode.SqlTimeout, RuleCode.DatabaseConnection];
    public bool Enabled { get; init; }
    public int PollSeconds { get; init; } = 30;
    public int LatenessSeconds { get; init; } = 10;
    public int ReplaySeconds { get; init; } = 120;
    public int SliceSeconds { get; init; } = 60;
    public int MaxPages { get; init; } = 20;
    public RuleSettings Http500 { get; init; } = new(Threshold: 5);
    public RuleSettings SqlTimeout { get; init; } = new();
    public RuleSettings DatabaseConnection { get; init; } = new();

    public RuleSettings For(RuleCode code) => code switch
    {
        RuleCode.Http500 => Http500, RuleCode.SqlTimeout => SqlTimeout,
        RuleCode.DatabaseConnection => DatabaseConnection,
        _ => throw new ArgumentOutOfRangeException(nameof(code))
    };

    public bool IsValid() => PollSeconds is >= 1 and <= 120 && LatenessSeconds is >= 0 and <= 120
        && ReplaySeconds is >= 0 and <= 600 && SliceSeconds is >= 1 and <= 300 && MaxPages is >= 1 and <= 40
        && SeqRules.All(code => For(code) is { Threshold: >= 1 and <= 100, WindowSeconds: >= 1 and <= 900, Version: >= 1 }
            and var rule && Enum.IsDefined(rule.Severity));
}

public sealed record FailureOccurrence(string Key, string Fingerprint, string Category, string Operation, TelemetryEvent Evidence);

public static class IncidentRules
{
    public static FailureOccurrence? Classify(long scopeId, RuleCode rule, TelemetryEvent item)
    {
        if (item.Start is not null || item.ServiceId <= 0 || item.Id.Length is < 1 or > 100 ||
            !item.Properties.TryGetValue("opspilot.failure", out var failure)) return null;
        var expected = rule switch
        {
            RuleCode.Http500 => "http-500", RuleCode.SqlTimeout => "sql-timeout",
            RuleCode.DatabaseConnection => "database-connection",
            RuleCode.ApplicationLogError when item.Severity == "Error" && SqlLogIdentity.TryParse(item.Id, out _, out _) =>
                "application-log-error",
            RuleCode.ApplicationLogError => "",
            _ => throw new ArgumentOutOfRangeException(nameof(rule))
        };
        if (expected.Length == 0 || failure != expected || (rule == RuleCode.Http500 &&
            item.Properties.GetValueOrDefault("http.response.status_code") != "500")) return null;
        var operation = item.Properties.GetValueOrDefault("opspilot.operation") ?? "unspecified";
        var scope = scopeId.ToString(CultureInfo.InvariantCulture);
        var service = item.ServiceId.ToString(CultureInfo.InvariantCulture);
        var fingerprint = rule == RuleCode.ApplicationLogError &&
            item.Properties.GetValueOrDefault(SqlLogIdentity.SourceProperty) is { Length: > 0 } sqlSource
            ? Hash(scope, expected, service, operation, sqlSource) : Hash(scope, expected, service, operation);
        var source = item.TraceId is { Length: 32 } trace && item.SpanId is { Length: 16 } span
            ? $"{trace}:{span}" : item.Id;
        return new FailureOccurrence(Hash(fingerprint, source), fingerprint, expected, operation, item);
    }

    public static IReadOnlyList<FailureOccurrence> FirstWindow(IEnumerable<FailureOccurrence> occurrences, RuleSettings rule)
    {
        var window = new Queue<FailureOccurrence>();
        foreach (var item in occurrences.DistinctBy(item => item.Key)
                     .OrderBy(item => item.Evidence.Timestamp).ThenBy(item => item.Key, StringComparer.Ordinal))
        {
            while (window.TryPeek(out var oldest) &&
                   item.Evidence.Timestamp - oldest.Evidence.Timestamp > TimeSpan.FromSeconds(rule.WindowSeconds))
                window.Dequeue();
            window.Enqueue(item);
            if (window.Count >= rule.Threshold) return window.ToArray();
        }
        return [];
    }

    private static string Hash(params string[] values) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('|', values))));
}

public static class IncidentLifecycle
{
    public static bool CanTransition(IncidentStatus current, IncidentStatus next) => (current, next) switch
    {
        (IncidentStatus.Open, IncidentStatus.Acknowledged) => true,
        (IncidentStatus.Acknowledged, IncidentStatus.Investigating) => true,
        (IncidentStatus.Open or IncidentStatus.Acknowledged or IncidentStatus.Investigating, IncidentStatus.Resolved) => true,
        (IncidentStatus.Resolved, IncidentStatus.Open) => true,
        _ => false
    };
}
