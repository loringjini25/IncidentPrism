using System.Data;
using System.Linq.Expressions;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using IncidentPrism.Application.Access;
using IncidentPrism.Application.Incidents;
using IncidentPrism.Application.Registry;
using IncidentPrism.Application.Telemetry;

namespace IncidentPrism.Infrastructure.Persistence.Incidents;

internal sealed class EfIncidents(OpsPilotDbContext db, TimeProvider clock) : IIncidentStore
{
    private IQueryable<Incident> Scoped(long scope) => db.Set<Incident>().Where(item => item.ScopeId == scope);
    private static readonly Expression<Func<Incident, IncidentItem>> Summary = item => new IncidentItem(
        item.Id, item.ScopeId, item.ServiceId, item.Service == null ? null : item.Service.Name, item.Title,
        item.Status, item.Severity, item.Origin, item.Rule, item.AssignedUserId,
        item.Assignee == null ? null : item.Assignee.DisplayName, item.OpenedUtc, item.UpdatedUtc, item.ResolvedUtc);

    public async Task<IncidentList> ListAsync(long scopeId, IncidentFilter filter, CancellationToken token)
    {
        var items = Scoped(scopeId);
        if (filter.Status is { } status) items = items.Where(item => item.Status == status);
        if (filter.Severity is { } severity) items = items.Where(item => item.Severity == severity);
        if (filter.Origin is { } origin) items = items.Where(item => item.Origin == origin);
        if (filter.AssignedUserId is { } user) items = items.Where(item => item.AssignedUserId == user);
        if (filter.From is { } from) items = items.Where(item => item.OpenedUtc >= from);
        if (filter.To is { } to) items = items.Where(item => item.OpenedUtc < to);
        if (!string.IsNullOrWhiteSpace(filter.Search)) items = items.Where(item => item.Title.Contains(filter.Search));
        var sorted = filter.Sort switch
        {
            "opened" => items.OrderByDescending(item => item.OpenedUtc),
            "severity" => items.OrderByDescending(item => item.Severity).ThenByDescending(item => item.UpdatedUtc),
            _ => items.OrderByDescending(item => item.UpdatedUtc)
        };
        var rows = await sorted.ThenByDescending(item => item.Id).Skip((filter.Page - 1) * filter.Limit)
            .Take(filter.Limit + 1).Select(Summary).ToListAsync(token);
        return new(rows.Take(filter.Limit).ToArray(), rows.Count > filter.Limit);
    }

    public async Task<IncidentDashboard> DashboardAsync(long scopeId, CancellationToken token)
    {
        var scope = Scoped(scopeId);
        var status = await scope.GroupBy(item => item.Status).Select(group => new { group.Key, Count = group.Count() }).ToListAsync(token);
        var severity = await scope.Where(item => item.Status != IncidentStatus.Resolved).GroupBy(item => item.Severity)
            .Select(group => new { group.Key, Count = group.Count() }).ToListAsync(token);
        var services = await scope.Where(item => item.Service != null && item.Status != IncidentStatus.Resolved)
            .GroupBy(item => new { item.ServiceId, item.Service!.Name })
            .Select(group => new { Label = group.Key.Name, Count = group.Count() }).OrderByDescending(item => item.Count)
            .ThenBy(item => item.Label).Take(10).ToListAsync(token);
        var recent = await scope.Where(item => item.Origin == IncidentOrigin.Automatic)
            .OrderByDescending(item => item.OpenedUtc).ThenByDescending(item => item.Id).Take(10).Select(Summary).ToListAsync(token);
        var checkpoints = await db.Set<DetectionProgress>().Where(item => item.ScopeId == scopeId).OrderBy(item => item.Rule)
            .Select(item => new DetectionCheckpoint(item.Rule, item.RuleVersion, item.WatermarkUtc, item.LastWindowStartUtc, item.LastSuccessUtc))
            .ToListAsync(token);
        return new(status.Select(item => new IncidentBucket(item.Key.ToString(), item.Count)).ToArray(),
            severity.Select(item => new IncidentBucket(item.Key.ToString(), item.Count)).ToArray(),
            services.Select(item => new IncidentBucket(item.Label, item.Count)).ToArray(), recent, checkpoints);
    }

    public async Task<IncidentDetail> GetAsync(long scopeId, long id, bool canManage, CancellationToken token)
    {
        var item = await Scoped(scopeId).AsNoTracking().Include(item => item.Service).Include(item => item.Assignee)
            .SingleOrDefaultAsync(item => item.Id == id, token) ?? throw Missing();
        return new(ToItem(item), item.Description, Convert.ToBase64String(item.Version), canManage);
    }

    private static IncidentItem ToItem(Incident item) => new(item.Id, item.ScopeId, item.ServiceId,
        item.Service?.Name, item.Title, item.Status, item.Severity, item.Origin, item.Rule,
        item.AssignedUserId, item.Assignee?.DisplayName, item.OpenedUtc, item.UpdatedUtc, item.ResolvedUtc);

    public async Task<IncidentPage<IncidentEntry>> TimelineAsync(long scopeId, long id, long after, CancellationToken token)
    {
        await RequireIncidentAsync(scopeId, id, token);
        var rows = await db.Set<IncidentEvent>().Where(item => item.IncidentId == id && item.Id > after)
            .OrderBy(item => item.Id).Take(51).Select(item => new IncidentEntry(item.Id, item.Kind, item.OccurredUtc,
                item.Actor == null ? null : item.Actor.DisplayName, item.Note, item.Transition == null ? null : item.Transition.From,
                item.Transition == null ? null : item.Transition.To, item.AssignedUserId,
                item.Assignee == null ? null : item.Assignee.DisplayName)).ToListAsync(token);
        return new(rows.Take(50).ToArray(), rows.Count > 50 ? rows[49].Id : null);
    }

    public async Task<IncidentPage<EvidenceItem>> EvidenceAsync(long scopeId, long id, long after, RegistryActor actor, CancellationToken token)
    {
        await RequireIncidentAsync(scopeId, id, token);
        var rows = await db.Set<IncidentEvidence>().Where(item => item.IncidentId == id && item.Id > after &&
                (actor.IsAdmin || db.ApplicationEnvironments.Any(scope => scope.ApplicationEnvironmentId == item.SourceScopeId &&
                    scope.Application.ArchivedUtc == null && db.Set<RegistryAccessGrant>().Any(grant =>
                        grant.UserId == actor.UserId && grant.ApplicationEnvironmentId == scope.ApplicationEnvironmentId))))
            .OrderBy(item => item.Id).Take(51).Select(item => new EvidenceItem(item.Id, item.SourceScopeId, item.Provider,
                item.Signal, item.SourceId, item.ObservedUtc, item.TraceId, item.SpanId, item.Excerpt)).ToListAsync(token);
        return new(rows.Take(50).ToArray(), rows.Count > 50 ? rows[49].Id : null);
    }

    private IQueryable<RegistryIdentity> EligibleResponders(long scope) => db.Set<RegistryIdentity>()
        .Where(user => user.DisabledUtc == null && db.Set<RegistryAccessGrant>().Any(grant =>
            grant.UserId == user.UserId && grant.ApplicationEnvironmentId == scope && grant.RoleId == RegistryRoles.Responder));

    public async Task<IReadOnlyList<RegistryUser>> RespondersAsync(long scopeId, CancellationToken token) =>
        await EligibleResponders(scopeId).OrderBy(user => user.DisplayName).ThenBy(user => user.UserId)
            .Take(200).Select(user => new RegistryUser(user.UserId, user.DisplayName)).ToListAsync(token);

    public Task<bool> CanManageAsync(long scopeId, RegistryActor actor, CancellationToken token) =>
        HasMutationAccessAsync(scopeId, actor.UserId, token);

    private Task<bool> HasMutationAccessAsync(long scopeId, long actorId, CancellationToken token) =>
        db.Set<RegistryIdentity>().AnyAsync(user => user.UserId == actorId && user.DisabledUtc == null &&
            (db.Set<RegistryUserRole>().Any(role => role.UserId == actorId && role.RoleId == RegistryRoles.Admin)
             || db.ApplicationEnvironments.Any(scope => scope.ApplicationEnvironmentId == scopeId && scope.Application.ArchivedUtc == null &&
                 db.Set<RegistryAccessGrant>().Any(grant => grant.UserId == actorId && grant.ApplicationEnvironmentId == scopeId &&
                     grant.RoleId == RegistryRoles.Responder))), token);

    public async Task<long> CreateAsync(long scopeId, long actorId, CreateIncident input, IReadOnlyList<TelemetryEvent> evidence, CancellationToken token)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, token);
        await RequireMutationAsync(scopeId, actorId, token);
        if (!await db.ApplicationEnvironments.AnyAsync(scope => scope.ApplicationEnvironmentId == scopeId &&
            scope.Application.ArchivedUtc == null, token)) throw Missing();
        if (input.ServiceId is { } service && !await db.Set<ServiceRegistration>().AnyAsync(item =>
            item.ServiceRegistrationId == service && item.ApplicationEnvironmentId == scopeId, token)) throw Missing();
        var now = clock.GetUtcNow();
        var item = new Incident { ScopeId = scopeId, ServiceId = input.ServiceId, Title = input.Title,
            Description = input.Description, Severity = input.Severity, OpenedUtc = now, UpdatedUtc = now };
        db.Add(item);
        db.Add(Entry(item, actorId, "Created", now, transition: new IncidentStatusHistory { To = IncidentStatus.Open }));
        if (input.Note is not null) db.Add(Entry(item, actorId, "Note", now, input.Note));
        db.AddRange(evidence.Select(record => IncidentEvidence.From(item, record)));
        await SaveAsync(token);
        Audit(db, actorId, scopeId, item.Id, "IncidentCreated", now);
        await SaveAsync(token);
        await transaction.CommitAsync(token);
        return item.Id;
    }

    public async Task ChangeAsync(long scopeId, long id, long actorId, IncidentAction action, IncidentChange input,
        byte[] version, CancellationToken token)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, token);
        await RequireMutationAsync(scopeId, actorId, token);
        var item = await Scoped(scopeId).SingleOrDefaultAsync(item => item.Id == id, token) ?? throw Missing();
        if (!item.Version.SequenceEqual(version)) throw Conflict("The incident changed. Refresh it before retrying.");
        var now = clock.GetUtcNow();
        IncidentStatusHistory? transition = null;
        var kind = action.ToString();
        switch (action)
        {
            case IncidentAction.Transition:
                var next = input.Status!.Value;
                if (!IncidentLifecycle.CanTransition(item.Status, next)) throw Conflict("This status transition is unavailable.");
                if (next == IncidentStatus.Open && item.Rule is not null)
                {
                    var active = await Scoped(scopeId).Where(other => other.Rule == item.Rule &&
                        other.Fingerprint == item.Fingerprint && other.Status != IncidentStatus.Resolved)
                        .Select(other => (long?)other.Id).FirstOrDefaultAsync(token);
                    if (active is not null) throw Conflict($"Incident #{active} is already active for this failure.");
                }
                transition = new() { From = item.Status, To = next };
                kind = next == IncidentStatus.Open ? "Reopened" : next.ToString();
                item.Status = next;
                item.ResolvedUtc = next == IncidentStatus.Resolved ? now : null;
                break;
            case IncidentAction.Assign:
                if (input.AssignedUserId is { } user && !await EligibleResponders(scopeId).AnyAsync(item => item.UserId == user, token))
                    throw new IncidentValidationException("Select an enabled Responder for this scope.");
                item.AssignedUserId = input.AssignedUserId;
                kind = "Assignment";
                break;
        }
        item.UpdatedUtc = now;
        db.Entry(item).Property(incident => incident.UpdatedUtc).IsModified = true;
        db.Add(Entry(item, actorId, kind, now, input.Note, transition, action == IncidentAction.Assign ? input.AssignedUserId : null));
        Audit(db, actorId, scopeId, item.Id, "Incident" + kind, now);
        await SaveAsync(token);
        await transaction.CommitAsync(token);
    }

    private async Task RequireMutationAsync(long scopeId, long actorId, CancellationToken token)
    {
        if (!await HasMutationAccessAsync(scopeId, actorId, token))
            throw new RegistryException(RegistryFailure.Forbidden, "Responder or administrator access is required.");
    }

    private async Task RequireIncidentAsync(long scopeId, long id, CancellationToken token)
    {
        if (!await Scoped(scopeId).AnyAsync(item => item.Id == id, token)) throw Missing();
    }

    private async Task SaveAsync(CancellationToken token)
    {
        try { await db.SaveChangesAsync(token); }
        catch (DbUpdateConcurrencyException) { throw Conflict("The incident changed. Refresh it before retrying."); }
        catch (Exception error) when (error.GetBaseException() is SqlException { Number: 2601 or 2627 or 1205 })
        { throw Conflict("A concurrent incident change occurred. Refresh it before retrying."); }
    }

    internal static IncidentEvent Entry(Incident item, long? actor, string kind, DateTimeOffset time,
        string? note = null, IncidentStatusHistory? transition = null, long? assignedUserId = null, string? occurrence = null) =>
        new() { Incident = item, ActorId = actor, Kind = kind, OccurredUtc = time, Note = note,
            Transition = transition, AssignedUserId = assignedUserId, OccurrenceKey = occurrence };

    internal static void Audit(OpsPilotDbContext db, long? actor, long? scope, long resource, string action, DateTimeOffset now,
        string resourceType = "Incident") =>
        db.Add(new RegistryAuditRecord { ActorUserId = actor, ApplicationEnvironmentId = scope, ResourceId = resource,
            ResourceType = resourceType, Action = action, Outcome = "Succeeded", OccurredUtc = now.UtcDateTime });

    private static RegistryException Missing() => new(RegistryFailure.NotFound, "Incident or scope not found.");
    private static RegistryException Conflict(string detail) => new(RegistryFailure.Conflict, detail);
}
