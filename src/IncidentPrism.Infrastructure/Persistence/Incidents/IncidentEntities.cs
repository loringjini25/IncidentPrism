using IncidentPrism.Application.Incidents;
using IncidentPrism.Application.Registry;
using IncidentPrism.Application.Telemetry;

namespace IncidentPrism.Infrastructure.Persistence.Incidents;

internal sealed class Incident
{
    public long Id { get; set; }
    public long ScopeId { get; init; }
    public ApplicationEnvironment Scope { get; private set; } = null!;
    public long? ServiceId { get; init; }
    public ServiceRegistration? Service { get; private set; }
    public long? AssignedUserId { get; set; }
    public RegistryIdentity? Assignee { get; private set; }
    public required string Title { get; init; }
    public string? Description { get; init; }
    public IncidentSeverity Severity { get; init; }
    public IncidentStatus Status { get; set; }
    public IncidentOrigin Origin { get; init; }
    public RuleCode? Rule { get; init; }
    public string? Fingerprint { get; init; }
    public DateTimeOffset OpenedUtc { get; init; }
    public DateTimeOffset UpdatedUtc { get; set; }
    public DateTimeOffset? ResolvedUtc { get; set; }
    public byte[] Version { get; set; } = [];
}

internal sealed class IncidentEvent
{
    public long Id { get; set; }
    public long IncidentId { get; init; }
    public required Incident Incident { get; init; }
    public long? ActorId { get; init; }
    public RegistryIdentity? Actor { get; private set; }
    public long? AssignedUserId { get; init; }
    public RegistryIdentity? Assignee { get; private set; }
    public required string Kind { get; init; }
    public string? Note { get; init; }
    public string? OccurrenceKey { get; init; }
    public DateTimeOffset OccurredUtc { get; init; }
    public IncidentStatusHistory? Transition { get; set; }
}

internal sealed class IncidentStatusHistory
{
    public long IncidentEventId { get; init; }
    public IncidentStatus? From { get; init; }
    public IncidentStatus To { get; init; }
}

internal sealed class IncidentEvidence
{
    public long Id { get; set; }
    public long IncidentId { get; init; }
    public required Incident Incident { get; init; }
    public long SourceScopeId { get; init; }
    public string Provider { get; init; } = "Seq";
    public string Signal { get; init; } = "Log";
    public required string SourceId { get; init; }
    public DateTimeOffset ObservedUtc { get; init; }
    public string? TraceId { get; init; }
    public string? SpanId { get; init; }
    public string? Excerpt { get; init; }

    public static IncidentEvidence From(Incident incident, TelemetryEvent item) => new()
    {
        Incident = incident, SourceScopeId = incident.ScopeId, SourceId = item.Id, ObservedUtc = item.Timestamp,
        Provider = incident.Rule == RuleCode.ApplicationLogError ? SqlLogIdentity.Provider : "Seq",
        TraceId = ValidHex(item.TraceId, 32), SpanId = ValidHex(item.SpanId, 16),
        Excerpt = item.Properties.GetValueOrDefault("opspilot.failure") switch
        {
            "http-500" => "HTTP 500",
            "sql-timeout" => "SQL command timeout",
            "database-connection" => "Database connection failure",
            "application-log-error" => SqlLogIdentity.Classification,
            _ => null
        }
    };

    private static string? ValidHex(string? value, int length) =>
        value is not null && value.Length == length && value.All(Uri.IsHexDigit) ? value : null;
}

internal sealed class DetectionProgress
{
    public long ScopeId { get; init; }
    public RuleCode Rule { get; init; }
    public int RuleVersion { get; set; }
    public DateTimeOffset WatermarkUtc { get; set; }
    public DateTimeOffset? LastWindowStartUtc { get; set; }
    public DateTimeOffset? LastSuccessUtc { get; set; }
    public string? Owner { get; set; }
    public DateTimeOffset? LeaseUntilUtc { get; set; }
    public long Fence { get; set; }
}

internal sealed class DetectionRuleOverride
{
    public RuleCode Rule { get; init; }
    public bool Enabled { get; set; }
}
