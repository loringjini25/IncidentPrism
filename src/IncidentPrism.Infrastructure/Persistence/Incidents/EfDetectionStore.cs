using System.Data;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using IncidentPrism.Application.Access;
using IncidentPrism.Application.Incidents;
using IncidentPrism.Application.Registry;

namespace IncidentPrism.Infrastructure.Persistence.Incidents;

internal sealed class EfDetectionStore(OpsPilotDbContext db) : IDetectionStore
{
    private IQueryable<DetectionProgress> Progress => db.Set<DetectionProgress>();
    private IQueryable<DetectionRuleOverride> Overrides => db.Set<DetectionRuleOverride>();

    public async Task<IReadOnlyList<long>> ScopesAsync(long after, CancellationToken token) =>
        await db.ApplicationEnvironments.Where(scope => scope.ApplicationEnvironmentId > after &&
            scope.Application.ArchivedUtc == null && db.Set<ServiceRegistration>().Any(service =>
                service.ApplicationEnvironmentId == scope.ApplicationEnvironmentId && service.Enabled))
            .OrderBy(scope => scope.ApplicationEnvironmentId).Select(scope => scope.ApplicationEnvironmentId).Take(32).ToListAsync(token);

    public Task<bool?> RuleOverrideAsync(RuleCode rule, CancellationToken token) =>
        Overrides.Where(item => item.Rule == rule).Select(item => (bool?)item.Enabled).SingleOrDefaultAsync(token);

    public async Task SetRuleOverrideAsync(RuleCode rule, bool enabled, long actorId, CancellationToken token)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, token);
        if (!await db.Set<RegistryUserRole>().AnyAsync(role => role.UserId == actorId && role.RoleId == RegistryRoles.Admin &&
            db.Set<RegistryIdentity>().Any(user => user.UserId == actorId && user.DisabledUtc == null), token))
            throw new RegistryException(RegistryFailure.Forbidden, "Administrator access is required.");
        var item = await Overrides.SingleOrDefaultAsync(item => item.Rule == rule, token);
        if (item is null) db.Add(new DetectionRuleOverride { Rule = rule, Enabled = enabled });
        else item.Enabled = enabled;
        await Progress.Where(item => item.Rule == rule).ExecuteUpdateAsync(update => update
            .SetProperty(item => item.Owner, (string?)null).SetProperty(item => item.LeaseUntilUtc, (DateTimeOffset?)null)
            .SetProperty(item => item.Fence, item => item.Fence + 1), token);
        EfIncidents.Audit(db, actorId, null, (long)rule, enabled ? "DetectionRuleEnabled" : "DetectionRuleDisabled",
            await DatabaseNowAsync(token), "DetectionRule");
        await db.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
    }

    public async Task<DetectionLease?> AcquireAsync(long scope, RuleCode code, int version, string owner,
        TimeSpan leaseDuration, TimeSpan initialLookback, CancellationToken token)
    {
        db.ChangeTracker.Clear();
        try
        {
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, token);
            if (await RuleOverrideAsync(code, token) == false) return null;
            var now = await DatabaseNowAsync(token);
            var progress = await db.Set<DetectionProgress>().FromSqlInterpolated(
                $"SELECT * FROM [dbo].[DetectionProgress] WITH (UPDLOCK, HOLDLOCK) WHERE [ScopeId] = {scope} AND [Rule] = {(int)code}")
                .SingleOrDefaultAsync(token);
            if (progress is null)
            {
                progress = new DetectionProgress { ScopeId = scope, Rule = code, RuleVersion = version,
                    WatermarkUtc = now - initialLookback };
                db.Add(progress);
            }
            else if (progress.LeaseUntilUtc > now || progress.RuleVersion > version) return null;
            progress.RuleVersion = version;
            progress.Owner = owner;
            progress.LeaseUntilUtc = now + leaseDuration;
            progress.Fence++;
            await db.SaveChangesAsync(token);
            await transaction.CommitAsync(token);
            return new(scope, code, owner, progress.Fence, version, progress.WatermarkUtc);
        }
        catch (Exception error) when (error.GetBaseException() is SqlException { Number: 1205 or 2601 or 2627 })
        {
            return null;
        }
        finally { db.ChangeTracker.Clear(); }
    }

    public async Task<DetectionCounts?> CommitAsync(DetectionLease lease, RuleSettings rule, DateTimeOffset from,
        DateTimeOffset to, IReadOnlyList<FailureOccurrence> occurrences, CancellationToken token)
    {
        db.ChangeTracker.Clear();
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, token);
        if (await RuleOverrideAsync(lease.Rule, token) == false) return null;
        var now = await DatabaseNowAsync(token);
        var progress = await Progress.SingleOrDefaultAsync(item => item.ScopeId == lease.ScopeId && item.Rule == lease.Rule &&
            item.Owner == lease.Owner && item.Fence == lease.Fence && item.RuleVersion == lease.Version &&
            item.WatermarkUtc == lease.Watermark && item.LeaseUntilUtc > now, token);
        if (progress is null || to <= lease.Watermark) return null;
        if (!await db.ApplicationEnvironments.AnyAsync(scope => scope.ApplicationEnvironmentId == lease.ScopeId &&
            scope.Application.ArchivedUtc == null, token)) return null;

        var unique = occurrences.Where(item => item.Evidence.Timestamp >= from && item.Evidence.Timestamp < to)
            .OrderBy(item => item.Evidence.Timestamp).ThenBy(item => item.Key, StringComparer.Ordinal)
            .DistinctBy(item => item.Key).ToArray();
        var counts = await SaveOccurrencesAsync(db, lease.ScopeId, lease.Rule, rule, now, unique, token);
        if (progress.LeaseUntilUtc <= await DatabaseNowAsync(token)) return null;
        progress.LastWindowStartUtc = from;
        progress.WatermarkUtc = to;
        progress.LastSuccessUtc = now;
        progress.Owner = null;
        progress.LeaseUntilUtc = null;
        await db.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
        return new(occurrences.Count, occurrences.Count - unique.Length + counts.Deduplicated, counts.Created);
    }

    // The calling worker holds its own fenced checkpoint in the same transaction as these writes.
    internal static async Task<DetectionCounts> SaveOccurrencesAsync(OpsPilotDbContext db, long scope, RuleCode code,
        RuleSettings rule, DateTimeOffset now, IReadOnlyList<FailureOccurrence> unique, CancellationToken token)
    {
        var serviceIds = unique.Select(item => item.Evidence.ServiceId).Distinct().ToArray();
        var knownServices = (await db.Set<ServiceRegistration>().Where(item => item.ApplicationEnvironmentId == scope &&
            serviceIds.Contains(item.ServiceRegistrationId)).Select(item => item.ServiceRegistrationId).ToListAsync(token)).ToHashSet();
        var keys = unique.Select(item => item.Key).ToArray();
        var persisted = (await db.Set<IncidentEvent>().Where(item => item.OccurrenceKey != null && keys.Contains(item.OccurrenceKey))
            .Select(item => item.OccurrenceKey!).ToListAsync(token)).ToHashSet(StringComparer.Ordinal);

        var created = 0;
        foreach (var group in unique.Where(item => knownServices.Contains(item.Evidence.ServiceId) && !persisted.Contains(item.Key))
                     .GroupBy(item => item.Fingerprint))
        {
            var prior = db.Set<Incident>().Where(item => item.ScopeId == scope && item.Rule == code &&
                item.Fingerprint == group.Key);
            var active = await prior.SingleOrDefaultAsync(item => item.Status != IncidentStatus.Resolved, token);
            var boundary = await db.Set<IncidentEvent>().Where(entry => entry.Kind == "Resolved" &&
                prior.Any(incident => incident.Id == entry.IncidentId)).MaxAsync(entry => (DateTimeOffset?)entry.OccurredUtc, token);
            var candidates = group.Where(item => boundary is null || item.Evidence.Timestamp > boundary).ToArray();
            if (candidates.Length == 0) continue;
            if (active is null)
            {
                var qualifying = IncidentRules.FirstWindow(candidates, rule);
                if (qualifying.Count == 0) continue;
                var first = qualifying[0];
                candidates = candidates.SkipWhile(item => item.Key != first.Key).ToArray();
                active = new Incident { ScopeId = scope, Rule = code, Fingerprint = group.Key,
                    Title = code switch
                    {
                        RuleCode.Http500 => "Repeated HTTP 500 failures",
                        RuleCode.SqlTimeout => "Repeated SQL command timeouts",
                        RuleCode.ApplicationLogError => "Repeated application log errors",
                        _ => "Repeated database connection failures"
                    }, Description = $"Operation: {first.Operation}", Severity = rule.Severity, Origin = IncidentOrigin.Automatic,
                    ServiceId = first.Evidence.ServiceId, OpenedUtc = now, UpdatedUtc = now };
                db.Add(active);
                db.Add(EfIncidents.Entry(active, null, "Detected", now,
                    transition: new IncidentStatusHistory { To = IncidentStatus.Open }));
                await db.SaveChangesAsync(token);
                EfIncidents.Audit(db, null, scope, active.Id, "IncidentDetected", now);
                created++;
            }

            active.UpdatedUtc = now;
            foreach (var occurrence in candidates)
            {
                db.Add(EfIncidents.Entry(active, null, "DetectionOccurrence", now,
                    occurrence: occurrence.Key));
                db.Add(IncidentEvidence.From(active, occurrence.Evidence));
            }
        }

        return new(unique.Count, persisted.Count, created);
    }

    public async Task ReleaseAsync(DetectionLease lease, CancellationToken token)
    {
        db.ChangeTracker.Clear();
        await Progress.Where(item => item.ScopeId == lease.ScopeId && item.Rule == lease.Rule &&
            item.Owner == lease.Owner && item.Fence == lease.Fence).ExecuteUpdateAsync(update => update
                .SetProperty(item => item.Owner, (string?)null).SetProperty(item => item.LeaseUntilUtc, (DateTimeOffset?)null), token);
    }

    private async Task<DateTimeOffset> DatabaseNowAsync(CancellationToken token) =>
        new(DateTime.SpecifyKind(await db.Database.SqlQueryRaw<DateTime>("SELECT SYSUTCDATETIME() AS [Value]").SingleAsync(token),
            DateTimeKind.Utc));
}
