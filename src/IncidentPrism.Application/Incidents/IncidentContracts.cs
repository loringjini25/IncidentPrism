using IncidentPrism.Application.Access;
using IncidentPrism.Application.Registry;
using IncidentPrism.Application.Telemetry;

namespace IncidentPrism.Application.Incidents;

public sealed record IncidentFilter(IncidentStatus? Status = null, IncidentSeverity? Severity = null, IncidentOrigin? Origin = null,
    long? AssignedUserId = null, DateTimeOffset? From = null, DateTimeOffset? To = null, string? Search = null,
    int Page = 1, int Limit = 25, string Sort = "updated");
public sealed record IncidentItem(long Id, long ScopeId, long? ServiceId, string? Service, string Title,
    IncidentStatus Status, IncidentSeverity Severity, IncidentOrigin Origin, RuleCode? Rule,
    long? AssignedUserId, string? Assignee, DateTimeOffset OpenedUtc, DateTimeOffset UpdatedUtc, DateTimeOffset? ResolvedUtc);
public sealed record IncidentList(IReadOnlyList<IncidentItem> Items, bool HasMore);
public sealed record IncidentDetail(IncidentItem Incident, string? Description, string Version, bool CanManage);
public sealed record IncidentCapabilities(bool CanManage, IReadOnlyList<RegistryUser> Responders);
public sealed record IncidentEntry(long Id, string Kind, DateTimeOffset OccurredUtc, string? Actor, string? Note,
    IncidentStatus? From, IncidentStatus? To, long? AssignedUserId, string? Assignee);
public sealed record EvidenceItem(long Id, long SourceScopeId, string Provider, string Signal, string SourceId,
    DateTimeOffset ObservedUtc, string? TraceId, string? SpanId, string? Excerpt);
public sealed record IncidentPage<T>(IReadOnlyList<T> Items, long? Next);
public sealed record IncidentBucket(string Label, int Count);
public sealed record IncidentDashboard(IReadOnlyList<IncidentBucket> Status, IReadOnlyList<IncidentBucket> Severity,
    IReadOnlyList<IncidentBucket> Services, IReadOnlyList<IncidentItem> Recent, IReadOnlyList<DetectionCheckpoint> Checkpoints);
public sealed record CreateIncident(string Title, string? Description, IncidentSeverity Severity, long? ServiceId,
    string? Note, IReadOnlyList<ManualEvidence>? Evidence);
public sealed record ManualEvidence(string SourceId, DateTimeOffset ObservedUtc);
public sealed record IncidentChange(string Version, IncidentStatus? Status = null, long? AssignedUserId = null, string? Note = null);
public enum IncidentAction { Transition, Assign, Comment, Note }
public sealed class IncidentValidationException(string message) : Exception(message);

public interface IIncidentStore
{
    Task<IncidentList> ListAsync(long scopeId, IncidentFilter filter, CancellationToken token);
    Task<IncidentDashboard> DashboardAsync(long scopeId, CancellationToken token);
    Task<IncidentDetail> GetAsync(long scopeId, long id, bool canManage, CancellationToken token);
    Task<IncidentPage<IncidentEntry>> TimelineAsync(long scopeId, long id, long after, CancellationToken token);
    Task<IncidentPage<EvidenceItem>> EvidenceAsync(long scopeId, long id, long after, RegistryActor actor, CancellationToken token);
    Task<IReadOnlyList<RegistryUser>> RespondersAsync(long scopeId, CancellationToken token);
    Task<bool> CanManageAsync(long scopeId, RegistryActor actor, CancellationToken token);
    Task<long> CreateAsync(long scopeId, long actorId, CreateIncident input, IReadOnlyList<TelemetryEvent> evidence, CancellationToken token);
    Task ChangeAsync(long scopeId, long id, long actorId, IncidentAction action, IncidentChange input, byte[] version, CancellationToken token);
}

public sealed class IncidentManagement(ICurrentRegistryActor actor, IServiceRegistry registry,
    IIncidentStore incidents, TelemetryExplorer telemetry)
{
    public async Task<IncidentList> ListAsync(long scope, IncidentFilter filter, CancellationToken token)
    {
        await ReaderAsync(scope, token);
        if (filter.Page is < 1 or > 400 || filter.Limit is < 1 or > 100 || filter.Search?.Length > 120 ||
            filter.Sort is not ("updated" or "opened" or "severity") || filter.From > filter.To ||
            filter.Status is { } status && !Enum.IsDefined(status) ||
            filter.Severity is { } severity && !Enum.IsDefined(severity) ||
            filter.Origin is { } origin && !Enum.IsDefined(origin))
            throw new IncidentValidationException("Invalid incident filters or page limits.");
        return await incidents.ListAsync(scope, filter, token);
    }

    public async Task<IncidentDashboard> DashboardAsync(long scope, CancellationToken token)
    {
        await ReaderAsync(scope, token);
        return await incidents.DashboardAsync(scope, token);
    }

    public async Task<IncidentDetail> GetAsync(long scope, long id, CancellationToken token)
    {
        var current = await ReaderAsync(scope, token);
        return await incidents.GetAsync(scope, id, await incidents.CanManageAsync(scope, current, token), token);
    }

    public async Task<IncidentPage<IncidentEntry>> TimelineAsync(long scope, long id, long after, CancellationToken token)
    {
        await ReaderAsync(scope, token);
        return await incidents.TimelineAsync(scope, id, after, token);
    }

    public async Task<IncidentPage<EvidenceItem>> EvidenceAsync(long scope, long id, long after, CancellationToken token) =>
        await incidents.EvidenceAsync(scope, id, after, await ReaderAsync(scope, token), token);

    public async Task<IReadOnlyList<RegistryUser>> RespondersAsync(long scope, CancellationToken token)
    {
        await ManagerAsync(scope, token);
        return await incidents.RespondersAsync(scope, token);
    }

    public async Task<IncidentCapabilities> CapabilitiesAsync(long scope, CancellationToken token)
    {
        var current = await ReaderAsync(scope, token);
        var canManage = await incidents.CanManageAsync(scope, current, token);
        return new(canManage, canManage ? await incidents.RespondersAsync(scope, token) : []);
    }

    public async Task<long> CreateAsync(long scope, CreateIncident input, CancellationToken token)
    {
        var current = await ManagerAsync(scope, token);
        var title = Clean(input.Title, 160, true)!;
        if (!Enum.IsDefined(input.Severity) || input.Evidence?.Count > 5 || input.ServiceId is <= 0)
            throw new IncidentValidationException("Choose a valid severity and service, with at most five evidence references.");
        var validated = input with { Title = title, Description = Clean(input.Description, 2000), Note = Clean(input.Note, 1000) };
        var evidence = new List<TelemetryEvent>();
        foreach (var link in (input.Evidence ?? []).DistinctBy(link => link.SourceId))
        {
            var page = await telemetry.SearchAsync(scope, TelemetrySignal.Logs, new(
                From: link.ObservedUtc.AddMinutes(-1), To: link.ObservedUtc.AddSeconds(1), Limit: 1), link.SourceId, token);
            evidence.Add(page.Items.FirstOrDefault() ?? throw Missing());
        }

        return await incidents.CreateAsync(scope, current.UserId, validated, evidence, token);
    }

    public async Task ChangeAsync(long scope, long id, IncidentAction action, IncidentChange input, CancellationToken token)
    {
        var current = await ManagerAsync(scope, token);
        if (input.Version is not { Length: 12 })
            throw new IncidentValidationException("Use the version returned by incident details.");
        var bytes = new byte[8];
        if (!Convert.TryFromBase64String(input.Version, bytes, out var written) || written != 8)
            throw new IncidentValidationException("Use the version returned by incident details.");
        if (action == IncidentAction.Transition && (input.Status is not { } status || !Enum.IsDefined(status)))
            throw new IncidentValidationException("Choose an incident status.");
        var note = Clean(input.Note, 1000, action is IncidentAction.Note or IncidentAction.Comment ||
            action == IncidentAction.Transition && input.Status == IncidentStatus.Resolved);
        await incidents.ChangeAsync(scope, id, current.UserId, action, input with { Note = note }, bytes, token);
    }

    private async Task<RegistryActor> ReaderAsync(long scope, CancellationToken token)
    {
        var current = await actor.GetAsync(token);
        if (current is null || !await registry.CanReadScopeAsync(current, scope, token)) throw Missing();
        return current;
    }

    private async Task<RegistryActor> ManagerAsync(long scope, CancellationToken token)
    {
        var current = await ReaderAsync(scope, token);
        if (!await incidents.CanManageAsync(scope, current, token))
            throw new RegistryException(RegistryFailure.Forbidden, "Responder or administrator access is required.");
        return current;
    }

    private static RegistryException Missing() => new(RegistryFailure.NotFound, "Resource not found.");

    private static string? Clean(string? value, int limit, bool required = false)
    {
        value = value?.Trim();
        if (value?.Length > limit || required && string.IsNullOrEmpty(value))
            throw new IncidentValidationException($"Enter valid incident text within {limit} characters.");
        return string.IsNullOrEmpty(value) ? null : value;
    }
}
