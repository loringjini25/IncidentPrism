using System.Globalization;

namespace IncidentPrism.Application.Telemetry;

public enum SqlLogLevel { Unknown, Information, Error }
public enum SqlLogOrder { Timestamp, Identifier }

public sealed record SqlLogRow(int LogId, DateTime? LoggedOnDate, SqlLogLevel Level, string? ApprovedEvent = null)
{
    public string Classification => ApprovedEvent ?? (Level switch
    {
        SqlLogLevel.Error => "Application Log Error",
        SqlLogLevel.Information => "Application Log Information",
        _ => "Unclassified Log"
    });
}

public sealed record SqlLogQuery(DateTime? From = null, DateTime? To = null, SqlLogLevel? Level = null,
    string? EventName = null, string? Text = null, SqlLogOrder Order = SqlLogOrder.Timestamp, int Limit = 30,
    string? Cursor = null);
public sealed record SqlLogPage(IReadOnlyList<SqlLogRow> Items, string? NextCursor);
public sealed record SqlLogDaily(DateTime Date, long Total, long Errors);
public sealed record SqlLogTotals(long Total, long Information, long Errors, long Unknown, int? LastLogId,
    DateTime? LastLoggedOnDate, IReadOnlyList<SqlLogDaily> Days);

public sealed record SqlLogConfiguration(bool Enabled = false, string? TimeZone = null, int PollSeconds = 30,
    int BatchSize = 100, int Overlap = 256, bool DetectErrors = true, int Threshold = 3, int WindowSeconds = 300)
{
    public TimeZoneInfo? Validate()
    {
        if (PollSeconds is < 5 or > 3600 || BatchSize is < 1 or > 250 || Overlap is < 0 or > 2000 ||
            Threshold is < 1 or > 100 || WindowSeconds is < 1 or > 900 || TimeZone?.Length > 128)
            throw new TelemetryValidationException("Invalid SQL log polling or detection settings.");
        if (string.IsNullOrWhiteSpace(TimeZone)) return null;
        try { return TimeZoneInfo.FindSystemTimeZoneById(TimeZone); }
        catch (Exception error) when (error is TimeZoneNotFoundException or InvalidTimeZoneException)
        { throw new TelemetryValidationException("Choose a recognized IANA or Windows source time zone."); }
    }
}

public sealed record SqlLogSourceView(long Id, long ScopeId, long ServiceId, string Name, SqlLogConfiguration Settings,
    int? BaselineLogId, int? LastProcessedLogId, DateTimeOffset? LastAttemptUtc, DateTimeOffset? LastSuccessUtc,
    string? LastError, string Status, int DetectedIncidents, int PendingExports, SqlLogMapping? Mapping = null,
    int? InitialLogId = null);
public sealed record SqlLogRegistration(long ServiceId, SqlLogConfiguration Settings, SqlLogMapping? Mapping = null,
    string? Name = null, int? InitialLogId = null);
public sealed record SqlLogBackfill(int FromId, int ToId, bool Import = false);
public sealed record SqlLogBackfillResult(int Matching, int Duplicates, int Imported, int Skipped);
public sealed record SqlLogDashboard(SqlLogSourceView Source, SqlLogTotals Totals, IReadOnlyList<SqlLogRow> Recent);

public interface ISqlLogReader
{
    bool Configured { get; }
    Task<int> HighWaterAsync(CancellationToken token);
    Task<SqlLogPage> SearchAsync(SqlLogQuery query, CancellationToken token);
    Task<SqlLogRow?> GetAsync(int logId, CancellationToken token);
    Task<SqlLogTotals> TotalsAsync(CancellationToken token);
    Task<IReadOnlyList<SqlLogRow>> BatchAsync(int after, int through, int limit, CancellationToken token);
}

public sealed class SqlLogUnavailableException(string category) : Exception
{
    public string Category { get; } = category;
}

public static class SqlLogIdentity
{
    public const string Provider = "SqlServerLogs";
    public const string SourceName = "SL_New Application Logs";
    public const string Classification = "Application Log Error";
    public const string EventProperty = "opspilot.sql.event";
    public const string SourceProperty = "opspilot.sql.source";
    public const string LogIdProperty = "opspilot.sql.log_id";

    public static string Id(long source, int log) => FormattableString.Invariant($"sql-log-{source}-{log}");

    public static bool TryParse(string? value, out long source, out int log)
    {
        source = 0;
        log = 0;
        if (value is null || !value.StartsWith("sql-log-", StringComparison.Ordinal)) return false;
        var parts = value[8..].Split('-', 2);
        return parts.Length == 2 &&
            long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out source) && source > 0 &&
            int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out log) && log > 0 &&
            value == Id(source, log);
    }

    public static SqlLogLevel Normalize(string? level) => level?.Trim().ToUpperInvariant() switch
    {
        "INFO" => SqlLogLevel.Information,
        "ERROR" => SqlLogLevel.Error,
        _ => SqlLogLevel.Unknown
    };

    public static DateTimeOffset? ToUtc(DateTime? timestamp, TimeZoneInfo? zone)
    {
        if (timestamp is not { } local || zone is null) return null;
        local = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
        if (zone.IsAmbiguousTime(local) || zone.IsInvalidTime(local)) return null;
        return new(TimeZoneInfo.ConvertTimeToUtc(local, zone), TimeSpan.Zero);
    }
}
