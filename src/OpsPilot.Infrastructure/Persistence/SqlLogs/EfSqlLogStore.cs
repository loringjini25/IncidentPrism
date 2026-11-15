using System.Data;
using Microsoft.EntityFrameworkCore;
using OpsPilot.Application.Access;
using OpsPilot.Application.Incidents;
using OpsPilot.Application.Registry;
using OpsPilot.Application.Telemetry;
using OpsPilot.Infrastructure.Persistence.Incidents;

namespace OpsPilot.Infrastructure.Persistence.SqlLogs;

internal sealed class EfSqlLogStore(OpsPilotDbContext db, TimeProvider clock) : ISqlLogStore
{
    private DbSet<SqlLogSource> Sources => db.Set<SqlLogSource>();
    private DbSet<ProcessedSqlLog> Records => db.Set<ProcessedSqlLog>();
    private IQueryable<SqlLogSource> Active => Sources.Where(item => item.Settings.Enabled && item.Service.Enabled &&
        item.Service.ApplicationEnvironmentId == item.ScopeId && item.Scope.Application.ArchivedUtc == null);
    private const int RetentionDays = 14;

    public async Task<IReadOnlyList<SqlLogSourceView>> ListAsync(long scope, CancellationToken token)
    {
        var list = await Sources.AsNoTracking().Where(item => item.ScopeId == scope)
            .Include(item => item.Service).OrderBy(item => item.Id).Take(20).ToListAsync(token);
        var views = new List<SqlLogSourceView>();
        foreach (var source in list) views.Add(await ViewAsync(source, token));
        return views;
    }

    public async Task<SqlLogSourceView?> FindAsync(long scope, long id, CancellationToken token) =>
        await Sources.AsNoTracking().Include(item => item.Service).SingleOrDefaultAsync(item => item.ScopeId == scope && item.Id == id, token)
            is { } source ? await ViewAsync(source, token) : null;

    private async Task<SqlLogSourceView> ViewAsync(SqlLogSource source, CancellationToken token)
    {
        var count = await db.Set<Incident>().CountAsync(item => item.ScopeId == source.ScopeId && item.ServiceId == source.ServiceId &&
            item.Rule == RuleCode.ApplicationLogError, token);
        var pending = await Pending(source.Id, clock.GetUtcNow()).CountAsync(token);
        var status = !source.Settings.Enabled || !source.Service.Enabled ? "Disabled" : source.LastError is not null ? "Degraded" :
            source.Checkpoint is null ? "Initializing" : source.Settings.TimeZone is null ? "Awaiting source time zone" : "Monitoring";
        return new(source.Id, source.ScopeId, source.ServiceId, SqlLogIdentity.SourceName, source.Settings, source.Baseline,
            source.Checkpoint, source.LastAttemptUtc, source.LastSuccessUtc, source.LastError, status, count, pending);
    }

    public async Task<SqlLogSourceView> RegisterAsync(long scope, SqlLogRegistration input, RegistryActor actor, CancellationToken token)
    {
        var config = Normalize(input.Settings);
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, token);
        await RequireAdminAsync(actor, token);
        var service = await db.Set<ServiceRegistration>().SingleOrDefaultAsync(item => item.ServiceRegistrationId == input.ServiceId &&
            item.ApplicationEnvironmentId == scope && item.Enabled && item.Scope.Application.ArchivedUtc == null, token) ?? throw Missing();
        var existing = await Sources.SingleOrDefaultAsync(item => item.Adapter == "sl-new", token);
        if (existing is not null)
        {
            if (existing.ScopeId != scope || existing.ServiceId != service.ServiceRegistrationId)
                throw new RegistryException(RegistryFailure.Conflict, "The allowlisted source already has a binding.");
            return await ViewAsync(existing, token);
        }
        var source = new SqlLogSource { ScopeId = scope, ServiceId = service.ServiceRegistrationId, Settings = config };
        Sources.Add(source);
        await db.SaveChangesAsync(token);
        EfIncidents.Audit(db, actor.UserId, scope, source.Id, "SqlLogSourceRegistered", clock.GetUtcNow(), "SqlLogSource");
        await db.SaveChangesAsync(token);
        await tx.CommitAsync(token);
        return await ViewAsync(source, token);
    }

    public async Task<SqlLogSourceView> ConfigureAsync(long scope, long id, SqlLogConfiguration config, RegistryActor actor,
        CancellationToken token)
    {
        config = Normalize(config);
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, token);
        await RequireAdminAsync(actor, token);
        var source = await Sources.Include(item => item.Service).SingleOrDefaultAsync(item =>
            item.ScopeId == scope && item.Id == id && item.Scope.Application.ArchivedUtc == null, token) ?? throw Missing();
        if (source.Settings.TimeZone is not null && config.TimeZone != source.Settings.TimeZone &&
            await Records.AnyAsync(item => item.SourceId == id && !item.Historical, token))
            throw new RegistryException(RegistryFailure.Conflict, "The source time zone cannot change after live events are recorded.");
        source.Settings = config;
        source.Fence++;
        source.Owner = null;
        source.LeaseUntilUtc = null;
        source.LastAttemptUtc = null;
        source.LastError = null;
        EfIncidents.Audit(db, actor.UserId, scope, id, "SqlLogSourceConfigured", clock.GetUtcNow(), "SqlLogSource");
        await db.SaveChangesAsync(token);
        await tx.CommitAsync(token);
        return await ViewAsync(source, token);
    }

    public async Task<SqlLogBackfillResult> BackfillAsync(long scope, long id, IReadOnlyList<SqlLogRow> rows, bool import,
        RegistryActor actor, CancellationToken token)
    {
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, token);
        await RequireAdminAsync(actor, token);
        var source = await Sources.SingleOrDefaultAsync(item => item.Id == id && item.ScopeId == scope &&
            item.Scope.Application.ArchivedUtc == null, token) ?? throw Missing();
        if (import && (source.Baseline is null || rows.Any(row => row.LogId > source.Baseline)))
            throw new TelemetryValidationException("Import only historical identifiers at or below the initial checkpoint.");
        var keys = rows.Select(item => item.LogId).ToArray();
        var known = (await Records.Where(item => item.SourceId == id && keys.Contains(item.LogId)).Select(item => item.LogId)
            .ToListAsync(token)).ToHashSet();
        var fresh = rows.Where(item => !known.Contains(item.LogId)).ToArray();
        if (import)
        {
            var zone = source.Settings.Validate();
            Records.AddRange(fresh.Select(row => NormalizeRow(id, row, zone, true)));
            EfIncidents.Audit(db, actor.UserId, scope, id, "SqlLogBackfillImported", clock.GetUtcNow(), "SqlLogSource");
            await db.SaveChangesAsync(token);
        }
        await tx.CommitAsync(token);
        return new(rows.Count, known.Count, import ? fresh.Length : 0, import ? known.Count : rows.Count);
    }

    public async Task<SqlLogLease?> AcquireAsync(string owner, CancellationToken token)
    {
        var now = clock.GetUtcNow();
        var eligible = Active.Where(item => (item.LeaseUntilUtc == null || item.LeaseUntilUtc <= now) &&
            (item.LastAttemptUtc == null || item.LastAttemptUtc.Value.AddSeconds(item.Settings.PollSeconds) <= now));
        var id = await eligible.OrderBy(item => item.LastAttemptUtc).Select(item => (long?)item.Id).FirstOrDefaultAsync(token);
        if (id is null) return null;
        var rows = await eligible.Where(item => item.Id == id).ExecuteUpdateAsync(update => update
            .SetProperty(item => item.Owner, owner).SetProperty(item => item.Fence, item => item.Fence + 1)
            .SetProperty(item => item.LeaseUntilUtc, now.AddSeconds(60)).SetProperty(item => item.LastAttemptUtc, now), token);
        if (rows == 0) return null;
        var source = await Sources.AsNoTracking().SingleAsync(item => item.Id == id, token);
        return source.Owner == owner ? new(source.Id, source.Fence, source.Settings, source.Baseline, source.Checkpoint) : null;
    }

    public async Task<bool> CommitAsync(SqlLogLease lease, int highWater, IReadOnlyList<SqlLogRow> rows, CancellationToken token)
    {
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, token);
        var now = clock.GetUtcNow();
        var source = await Owned(lease).SingleOrDefaultAsync(token);
        if (source is null || source.Checkpoint != lease.Checkpoint) return false;
        if (lease.Checkpoint is null)
        {
            source.Baseline = highWater;
            source.Checkpoint = highWater;
        }
        else if (source.Settings.Validate() is { } zone)
        {
            var fresh = await SaveLiveAsync(source, rows, zone, token);
            if (fresh.Length > 0 && source.Settings.DetectErrors)
            {
                var errors = fresh.Where(row => row.Level == SqlLogLevel.Error && row.ObservedUtc <= now.AddMinutes(5)).ToArray();
                if (errors.Length > 0)
                {
                    var from = errors.Min(row => row.ObservedUtc!.Value).AddSeconds(-source.Settings.WindowSeconds);
                    var through = errors.Max(row => row.ObservedUtc!.Value).AddSeconds(source.Settings.WindowSeconds);
                    var candidates = await Records.AsNoTracking().Where(row => row.SourceId == source.Id && !row.Historical &&
                        row.Level == SqlLogLevel.Error && row.ObservedUtc >= from && row.ObservedUtc <= through &&
                        row.ObservedUtc <= now.AddMinutes(5)).OrderBy(row => row.ObservedUtc).ThenBy(row => row.LogId)
                        .Take(3001).ToArrayAsync(token);
                    if (candidates.Length > 3000) throw new SqlLogUnavailableException("Source detection window exceeded its record budget");
                    var failures = candidates.Select(row => IncidentRules.Classify(source.ScopeId, RuleCode.ApplicationLogError,
                        Evidence(source, row))!).OrderBy(item => item.Evidence.Timestamp).ThenBy(item => item.Key, StringComparer.Ordinal).ToArray();
                    await EfDetectionStore.SaveOccurrencesAsync(db, source.ScopeId, RuleCode.ApplicationLogError,
                        new(Threshold: source.Settings.Threshold, WindowSeconds: source.Settings.WindowSeconds), now, failures, token);
                }
            }
            source.Checkpoint = Math.Max(lease.Checkpoint.Value, highWater);
        }
        if (source.LeaseUntilUtc <= clock.GetUtcNow()) return false;
        source.LastSuccessUtc = now;
        source.LastError = null;
        await db.SaveChangesAsync(token);
        await tx.CommitAsync(token);
        return true;
    }

    private async Task<ProcessedSqlLog[]> SaveLiveAsync(SqlLogSource source, IReadOnlyList<SqlLogRow> rows, TimeZoneInfo zone,
        CancellationToken token)
    {
        var eligible = rows.Where(row => row.LogId > source.Baseline).DistinctBy(row => row.LogId).ToArray();
        var keys = eligible.Select(row => row.LogId).ToArray();
        var known = (await Records.Where(row => row.SourceId == source.Id && keys.Contains(row.LogId)).Select(row => row.LogId)
            .ToListAsync(token)).ToHashSet();
        var fresh = eligible.Where(row => !known.Contains(row.LogId)).Select(row => NormalizeRow(source.Id, row, zone, false)).ToArray();
        Records.AddRange(fresh);
        await db.SaveChangesAsync(token);
        return fresh.Where(row => row.ObservedUtc.HasValue).ToArray();
    }

    private static ProcessedSqlLog NormalizeRow(long id, SqlLogRow row, TimeZoneInfo? zone, bool historical) => new()
    {
        SourceId = id, LogId = row.LogId, LoggedOnDate = row.LoggedOnDate, ObservedUtc = SqlLogIdentity.ToUtc(row.LoggedOnDate, zone),
        Level = row.Level, EventName = row.Classification, Historical = historical
    };

    private static TelemetryEvent Evidence(SqlLogSource source, ProcessedSqlLog row) => new(
        SqlLogIdentity.Id(source.Id, row.LogId), row.ObservedUtc!.Value, null, source.ServiceId, SqlLogIdentity.SourceName,
        "Error", SqlLogIdentity.Classification, null, null, null, new Dictionary<string, string>
        {
            ["opspilot.failure"] = "application-log-error", ["opspilot.operation"] = "sql-server-logs"
        });

    public async Task<IReadOnlyList<SqlLogExport>> PendingAsync(SqlLogLease lease, CancellationToken token)
    {
        var source = await Owned(lease).AsNoTracking().Include(item => item.Service).Include(item => item.Scope)
            .ThenInclude(item => item.Environment).SingleOrDefaultAsync(token);
        if (source is null) return [];
        var binding = new ProducerBinding(new(source.ServiceId, source.ScopeId, source.Service.Namespace, source.Service.Name,
            source.Service.Enabled), source.Scope.Environment.Code);
        var rows = await Pending(source.Id, clock.GetUtcNow()).AsNoTracking().OrderBy(row => row.LogId).Take(100).ToListAsync(token);
        return rows.Select(row => new SqlLogExport(binding, source.Id, new(row.LogId, row.LoggedOnDate, row.Level, row.EventName),
            row.ObservedUtc!.Value)).ToArray();
    }

    private IQueryable<ProcessedSqlLog> Pending(long id, DateTimeOffset now) => Records.Where(row => row.SourceId == id &&
        !row.Historical && row.CollectorAcceptedUtc == null && row.ObservedUtc >= now.AddDays(-RetentionDays) &&
        row.ObservedUtc <= now.AddMinutes(5));

    public async Task MarkAcceptedAsync(SqlLogLease lease, IReadOnlyList<int> ids, CancellationToken token)
    {
        var now = clock.GetUtcNow();
        await Records.Where(row => row.SourceId == lease.Id && ids.Contains(row.LogId) && Owned(lease).Any())
            .ExecuteUpdateAsync(update => update.SetProperty(row => row.CollectorAcceptedUtc, now), token);
    }

    public async Task ReleaseAsync(SqlLogLease lease, string? error, CancellationToken token) =>
        await Sources.Where(row => row.Id == lease.Id && row.Fence == lease.Fence).ExecuteUpdateAsync(update =>
            update.SetProperty(row => row.Owner, (string?)null).SetProperty(row => row.LeaseUntilUtc, (DateTimeOffset?)null)
                .SetProperty(row => row.LastError, error), token);

    private IQueryable<SqlLogSource> Owned(SqlLogLease lease)
    {
        var now = clock.GetUtcNow();
        return Active.Where(row => row.Id == lease.Id && row.Fence == lease.Fence && row.Owner != null && row.LeaseUntilUtc > now);
    }

    private async Task RequireAdminAsync(RegistryActor actor, CancellationToken token)
    {
        if (!actor.IsAdmin || !await db.Set<RegistryUserRole>().AnyAsync(role => role.UserId == actor.UserId &&
            role.RoleId == RegistryRoles.Admin && db.Set<RegistryIdentity>().Any(user => user.UserId == actor.UserId &&
                user.DisabledUtc == null), token))
            throw new RegistryException(RegistryFailure.Forbidden, "Administrator access is required.");
    }

    private static SqlLogConfiguration Normalize(SqlLogConfiguration config)
    {
        config.Validate();
        return config with { TimeZone = string.IsNullOrWhiteSpace(config.TimeZone) ? null : config.TimeZone };
    }

    private static RegistryException Missing() => new(RegistryFailure.NotFound, "SQL log source or service not found.");
}
