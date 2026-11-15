using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using IncidentPrism.Application.Access;
using IncidentPrism.Application.Analysis;
using IncidentPrism.Application.Incidents;
using IncidentPrism.Application.Telemetry;
using IncidentPrism.Application.Knowledge;
using IncidentPrism.Infrastructure.Persistence.Knowledge;
using IncidentPrism.Infrastructure.Persistence.Incidents;

namespace IncidentPrism.Infrastructure.Persistence.Analysis;

internal sealed partial class EfAnalysisStore(OpsPilotDbContext db) : IAnalysisStore, IInvestigationStore
{
    private DbSet<InvestigationRun> Runs => db.Set<InvestigationRun>();
    private DbSet<InvestigationCitation> Citations => db.Set<InvestigationCitation>();
    private static readonly Expression<Func<InvestigationRun, AnalysisRun>> Summary = item => new AnalysisRun(
        item.Id, item.IncidentId, item.Status, item.Provider, item.Model, item.PromptVersion, item.SchemaVersion,
        item.RequestedUtc, item.StartedUtc, item.FinishedUtc, item.Attempts, item.Failure, item.InputTokens, item.OutputTokens,
        item.ProviderMs, item.EstimatedUsd, item.PricingVersion, item.Investigation, item.Question, item.ProviderRequests);

    public async Task<AnalysisAccess> AccessAsync(long user, long scope, long incident, CancellationToken token)
    {
        var result = await db.Set<Incident>().Where(item => item.Id == incident && item.ScopeId == scope)
            .Select(item => !db.Set<RegistryIdentity>().Any(identity => identity.UserId == user && identity.DisabledUtc == null)
                ? AnalysisAccess.None
                : db.Set<RegistryUserRole>().Any(role => role.UserId == user && role.RoleId == RegistryRoles.Admin)
                    ? AnalysisAccess.Manage
                    : item.Scope.Application.ArchivedUtc != null ? AnalysisAccess.None
                    : db.Set<RegistryAccessGrant>().Any(grant => grant.UserId == user && grant.ApplicationEnvironmentId == scope &&
                        grant.RoleId == RegistryRoles.Responder) ? AnalysisAccess.Manage
                    : db.Set<RegistryAccessGrant>().Any(grant => grant.UserId == user && grant.ApplicationEnvironmentId == scope &&
                        grant.RoleId == RegistryRoles.Viewer) ? AnalysisAccess.Read : AnalysisAccess.None).SingleOrDefaultAsync(token);
        return result;
    }

    public async Task<IReadOnlyList<EvidenceItem>> EvidenceAsync(AnalysisLease lease, CancellationToken token) =>
        await db.Set<IncidentEvidence>().Where(item => item.IncidentId == lease.IncidentId &&
                item.Incident.ScopeId == lease.ScopeId && item.SourceScopeId == lease.ScopeId &&
                (item.Provider == "Seq" || (lease.Provider == "fixture" && item.Provider == SqlLogIdentity.Provider)))
            .OrderByDescending(item => item.ObservedUtc).ThenBy(item => item.Id).Take(8)
            .Select(item => new EvidenceItem(item.Id, item.SourceScopeId, item.Provider, item.Signal, item.SourceId,
                item.ObservedUtc, item.TraceId, item.SpanId, null)).ToListAsync(token);

    public async Task<IReadOnlyList<AnalysisCitation>> TimelineAsync(AnalysisLease lease, CancellationToken token)
    {
        var rows = await db.Set<IncidentEvent>().Where(item => item.IncidentId == lease.IncidentId &&
                item.Incident.ScopeId == lease.ScopeId &&
                (item.Transition != null || item.Kind == "Note" || item.Kind == "Comment" || item.Kind == "Assignment"))
            .OrderByDescending(item => item.Id).Take(5)
            .Select(item => new { item.Id, item.OccurredUtc, item.Kind, Status = item.Transition == null ? null : (IncidentStatus?)item.Transition.To })
            .ToListAsync(token);
        return rows.Select(item => new AnalysisCitation("", "Timeline", item.OccurredUtc,
            item.Status is { } status ? $"Incident status recorded as {status}." : item.Kind switch
            {
                "Note" => "An investigation note was recorded.",
                "Comment" => "A comment was recorded.",
                _ => "An assignment was recorded."
            }, TimelineId: item.Id)).ToArray();
    }

    public Task<AnalysisRun?> FindRequestAsync(long user, long incident, Guid key, CancellationToken token) =>
        Runs.Where(item => item.RequesterId == user && item.IncidentId == incident && item.IdempotencyKey == key)
            .Select(Summary).SingleOrDefaultAsync(token);

    private IQueryable<InvestigationRun> Scoped(long scope, long incident) =>
        Runs.Where(item => item.IncidentId == incident && item.Incident.ScopeId == scope);

    public async Task<AnalysisRun> EnqueueAsync(long scope, long incident, long user, Guid key, AnalysisSettings options,
        CancellationToken token, bool investigation = false, string? question = null)
    {
        await using var transaction = await LockAsync(token);
        if (await AccessAsync(user, scope, incident, token) != AnalysisAccess.Manage) throw AnalysisManagement.Missing();
        if (await FindRequestAsync(user, incident, key, token) is { } existing) return existing;
        var now = await NowAsync(token);
        if (await Runs.CountAsync(item => item.RequesterId == user && item.RequestedUtc >= now.AddHours(-1), token) >= options.RequestsPerUserPerHour ||
            await Runs.CountAsync(item => item.Status == AnalysisStatus.Pending, token) >= options.MaxPending)
            throw new AnalysisRequestException(429, "The AI request limit is reached. Try again later.");
        var run = new InvestigationRun { IncidentId = incident, RequesterId = user, IdempotencyKey = key,
            Provider = options.Provider, Model = options.EffectiveModel, RequestedUtc = now,
            PromptVersion = investigation ? InvestigationTools.PromptVersion : AnalysisOutput.PromptVersion,
            SchemaVersion = AnalysisOutput.SchemaVersion,
            Investigation = investigation, Question = question };
        Runs.Add(run);
        await db.SaveChangesAsync(token);
        Audit(run, scope, investigation ? "InvestigationRequested" : "AnalysisRequested", now, user);
        await db.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
        return await Runs.Where(item => item.Id == run.Id).Select(Summary).SingleAsync(token);
    }

    public async Task<IReadOnlyList<AnalysisRun>> ListAsync(long scope, long incident, bool completedOnly, long before, CancellationToken token,
        bool investigation = false) =>
        await Scoped(scope, incident).Where(item => item.Investigation == investigation && (before == 0 || item.Id < before) &&
            (!completedOnly || item.Status == AnalysisStatus.Completed)).OrderByDescending(item => item.Id).Take(20).Select(Summary).ToListAsync(token);

    public Task<AnalysisRun?> GetAsync(long scope, long incident, long run, CancellationToken token) =>
        Scoped(scope, incident).Where(item => item.Id == run).Select(Summary).SingleOrDefaultAsync(token);

    public async Task<AnalysisResult?> ResultAsync(long scope, long incident, long run, CancellationToken token)
    {
        var json = await Scoped(scope, incident).Where(item => item.Id == run && item.Status == AnalysisStatus.Completed)
            .Select(item => item.ReportJson).SingleOrDefaultAsync(token);
        if (json is null) return null;
        if (await Citations.AnyAsync(item => item.RunId == run && (item.SourceScopeId != scope ||
                item.EvidenceReferenceId != null && !db.Set<IncidentEvidence>().Any(source =>
                    source.Id == item.EvidenceReferenceId && source.IncidentId == incident && source.SourceScopeId == scope) ||
                item.TimelineId != null && !db.Set<IncidentEvent>().Any(source =>
                    source.Id == item.TimelineId && source.IncidentId == incident)), token)) return null;
        var items = await Citations.Where(item => item.RunId == run && item.SourceScopeId == scope)
            .OrderBy(item => item.CitationId.Length).ThenBy(item => item.CitationId)
            .Select(item => new AnalysisCitation(item.CitationId, item.Kind, item.ObservedUtc, item.Text,
                item.TimelineId, item.EventId, item.TraceId, item.EvidenceReferenceId,
                item.KnowledgeChunk != null && item.KnowledgeChunk.Version.Document.ScopeId == scope &&
                    item.KnowledgeChunk.Version.State == Publication.Published && item.KnowledgeChunk.Version.Document.State == Publication.Published
                    ? new KnowledgeLink(item.KnowledgeChunk.Version.DocumentId, item.KnowledgeChunk.VersionId, item.KnowledgeChunk.Id)
                    : null,
                item.Kind == "Knowledge" && (item.KnowledgeChunk == null || item.KnowledgeChunk.Version.Document.ScopeId != scope ||
                    item.KnowledgeChunk.Version.State != Publication.Published ||
                    item.KnowledgeChunk.Version.Document.State != Publication.Published) ||
                item.Kind == "RelatedIncident" && !db.Set<Incident>().Any(source =>
                    source.Id == item.HistoricalIncidentId && source.ScopeId == scope && source.Status == IncidentStatus.Resolved),
                db.Set<Incident>().Any(source => source.Id == item.HistoricalIncidentId && source.ScopeId == scope &&
                    source.Status == IncidentStatus.Resolved) ? item.HistoricalIncidentId : null, item.ToolSequence)).ToListAsync(token);
        return new(AnalysisOutput.ReadPersisted(json), items);
    }

    public async Task CancelAsync(long scope, long incident, long id, RegistryActor actor, CancellationToken token)
    {
        await using var transaction = await LockAsync(token);
        if (await AccessAsync(actor.UserId, scope, incident, token) != AnalysisAccess.Manage) throw AnalysisManagement.Missing();
        var run = await Scoped(scope, incident).SingleOrDefaultAsync(item => item.Id == id, token)
            ?? throw AnalysisManagement.Missing();
        if (run.RequesterId != actor.UserId && !await db.Set<RegistryUserRole>().AnyAsync(role =>
                role.UserId == actor.UserId && role.RoleId == RegistryRoles.Admin, token))
            throw new AnalysisRequestException(403, "Only the requester or an administrator can cancel this run.");
        if (run.Status != AnalysisStatus.Pending) throw new AnalysisRequestException(409, "Only pending analysis can be cancelled.");
        var now = await NowAsync(token);
        End(run, AnalysisStatus.Cancelled, null, now);
        Audit(run, scope, run.Investigation ? "InvestigationCancelled" : "AnalysisCancelled", now, actor.UserId);
        await db.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
    }

    public async Task<AnalysisLease?> ClaimAsync(AnalysisSettings options, CancellationToken token)
    {
        db.ChangeTracker.Clear();
        await using var transaction = await LockAsync(token);
        var now = await NowAsync(token);
        var expired = await Runs.Include(item => item.Incident).Where(item => item.Status == AnalysisStatus.Running &&
            item.LeaseUntilUtc <= now).OrderBy(item => item.Id).Take(20).ToListAsync(token);
        foreach (var run in expired)
        {
            if (run.ReservedUtc is null && run.Attempts < 2)
            {
                run.Status = AnalysisStatus.Pending;
                run.Owner = null;
                run.LeaseUntilUtc = null;
                Audit(run, run.Incident.ScopeId, "AnalysisRequeued", now);
                continue;
            }
            End(run, AnalysisStatus.Failed, run.ReservedUtc is null ? "worker_interrupted" : "provider_outcome_unknown", now);
            if (run.Investigation) await CloseCallsAsync(run, run.Incident.ScopeId, now, "worker_interrupted", token);
            Audit(run, run.Incident.ScopeId, "AnalysisFailed", now);
        }
        await db.SaveChangesAsync(token);

        InvestigationRun? next = null;
        if (await Runs.CountAsync(item => item.Status == AnalysisStatus.Running, token) < options.MaxConcurrent)
        {
            next = await Runs.Include(item => item.Incident).Where(item => item.Status == AnalysisStatus.Pending)
                .OrderBy(item => item.Id).FirstOrDefaultAsync(token);
            if (next is not null)
            {
                next.Status = AnalysisStatus.Running;
                next.Owner = Guid.NewGuid();
                next.LeaseUntilUtc = now.AddMinutes(2);
                next.StartedUtc ??= now;
                next.Attempts++;
                Audit(next, next.Incident.ScopeId, "AnalysisClaimed", now);
                await db.SaveChangesAsync(token);
            }
        }
        await transaction.CommitAsync(token);
        return next is null ? null : new(next.Id, next.IncidentId, next.Incident.ScopeId, next.RequesterId, next.Owner!.Value,
            next.Provider, next.Model, next.PromptVersion, next.SchemaVersion, next.Investigation, next.Question);
    }

    public async Task<string?> ReserveAsync(AnalysisLease lease, AnalysisSettings options, CancellationToken token)
    {
        db.ChangeTracker.Clear();
        await using var transaction = await LockAsync(token);
        var now = await NowAsync(token);
        var run = await OwnedAsync(lease, now, token);
        if (run is null || run.ReservedUtc is not null) return "lease_lost";
        if (await AccessAsync(lease.RequesterId, lease.ScopeId, lease.IncidentId, token) != AnalysisAccess.Manage) return "access_revoked";
        var start = new DateTimeOffset(now.UtcDateTime.Date, TimeSpan.Zero);
        var usage = Runs.Where(item => item.ReservedUtc >= start ||
            item.ReservedUtc != null && item.Status == AnalysisStatus.Running);
        var charged = await usage.SumAsync(item => (long)item.ChargedTokens, token);
        var inputLimit = run.Investigation ? options.InvestigationInputTokens : options.InputTokens;
        var reservation = inputLimit + options.OutputTokens;
        if (charged + reservation > options.DailyTokens) return "budget_exhausted";
        if (run.Provider == "openai")
        {
            var estimate = options.Estimate(inputLimit, options.OutputTokens);
            if (!options.HasApprovedBudget || await usage.SumAsync(item => item.EstimatedUsd, token) + estimate > options.DailyUsdLimit)
                return "budget_exhausted";
            run.EstimatedUsd = estimate;
            run.PricingVersion = options.PricingVersion;
        }
        run.ReservedUtc = now;
        run.ChargedTokens = reservation;
        Audit(run, lease.ScopeId, "AnalysisProviderAttempt", now);
        await db.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
        return null;
    }

    public async Task FinishAsync(AnalysisLease lease, AnalysisCompletion completion, AnalysisSettings options, CancellationToken token)
    {
        db.ChangeTracker.Clear();
        await using var transaction = await LockAsync(token);
        var now = await NowAsync(token);
        var run = await OwnedAsync(lease, now, token);
        if (run is null) return;

        var failure = completion.Failure;
        if (await AccessAsync(lease.RequesterId, lease.ScopeId, lease.IncidentId, token) != AnalysisAccess.Manage)
            failure = "access_revoked";
        if (run.Investigation) await CloseCallsAsync(run, lease.ScopeId, now, failure ?? "investigation_incomplete", token);

        run.ProviderMs = completion.ProviderMs;
        if (run.Provider == "fixture" && run.ReservedUtc is not null) run.ChargedTokens = 0;
        if (completion.Reply is { InputTokens: >= 0 and <= 1_000_000, OutputTokens: >= 0 and <= 1_000_000 } usage)
        {
            run.InputTokens = usage.InputTokens;
            run.OutputTokens = usage.OutputTokens;
            run.ChargedTokens = usage.InputTokens.Value + usage.OutputTokens.Value;
            run.EstimatedUsd = run.Provider == "openai" ? options.Estimate(usage.InputTokens.Value, usage.OutputTokens.Value) : null;
            if (usage.InputTokens > (run.Investigation ? options.InvestigationInputTokens : options.InputTokens) ||
                usage.OutputTokens > options.OutputTokens) failure = "token_limit";
        }

        if (failure is null && completion.Result is { } candidate)
        {
            if (run.Investigation)
            {
                var toolSequences = await Calls.Where(item => item.RunId == run.Id && item.Status == "succeeded")
                    .Select(item => item.Sequence).ToListAsync(token);
                if (candidate.Citations.Any(item => item.ToolSequence is { } sequence && !toolSequences.Contains(sequence) ||
                    (item.Kind is "Statistics" or "RelatedIncident" or "Knowledge") && item.ToolSequence is null))
                    failure = "invalid_tool_citation";
            }
            foreach (var citation in candidate.Citations.Where(item => item.Kind == "RelatedIncident"))
            {
                if (citation.HistoricalIncidentId is null || !await db.Set<Incident>().AnyAsync(item =>
                    item.Id == citation.HistoricalIncidentId && item.Id != lease.IncidentId && item.ScopeId == lease.ScopeId &&
                    item.Status == IncidentStatus.Resolved && db.Set<Incident>().Any(current =>
                        current.Id == lease.IncidentId && current.Rule == item.Rule && current.ServiceId == item.ServiceId &&
                        current.OpenedUtc > item.ResolvedUtc), token))
                    failure = "historical_source_changed";
            }
            foreach (var citation in candidate.Citations.Where(item => item.Kind == "Knowledge"))
            {
                if (run.Provider != "fixture" || citation.Knowledge is not { } source ||
                    !await db.Set<DocumentChunk>().AnyAsync(item => item.Id == source.ChunkId &&
                        item.VersionId == source.VersionId && item.Version.DocumentId == source.DocumentId &&
                        item.Version.Document.ScopeId == lease.ScopeId && item.Version.Document.AllowFixtureAnalysis &&
                        item.Version.Document.State == Publication.Published && item.Version.State == Publication.Published &&
                        item.Version.Number == item.Version.Document.CurrentVersion, token))
                    failure = "knowledge_source_changed";
            }
        }
        if (failure is null && completion.Result is { } result && run.ReservedUtc is not null)
        {
            run.ReportJson = AnalysisOutput.Serialize(result.Report);
            Citations.AddRange(result.Citations.Select(item => new InvestigationCitation
            {
                RunId = run.Id, SourceScopeId = lease.ScopeId, CitationId = item.Id, Kind = item.Kind, ObservedUtc = item.ObservedUtc,
                Text = item.Kind == "Knowledge" ? "Approved knowledge section" : item.Text,
                TimelineId = item.TimelineId, EventId = item.EventId, TraceId = item.TraceId,
                KnowledgeChunkId = item.Knowledge?.ChunkId,
                HistoricalIncidentId = item.HistoricalIncidentId,
                ToolSequence = item.ToolSequence,
                EvidenceReferenceId = item.EvidenceReferenceId
            }));
            End(run, AnalysisStatus.Completed, null, now);
            Audit(run, lease.ScopeId, run.Investigation ? "InvestigationCompleted" : "AnalysisCompleted", now);
        }
        else
        {
            End(run, AnalysisStatus.Failed, failure ?? "invalid_output", now);
            Audit(run, lease.ScopeId, failure is "investigation_budget_exhausted" or "budget_exhausted"
                ? "InvestigationBudgetExhausted" : "AnalysisFailed", now);
        }
        await db.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
    }

    private Task<InvestigationRun?> OwnedAsync(AnalysisLease lease, DateTimeOffset now, CancellationToken token) =>
        Runs.SingleOrDefaultAsync(item => item.Id == lease.Id && item.Owner == lease.Owner &&
            item.Status == AnalysisStatus.Running && item.LeaseUntilUtc > now, token);

    private static void End(InvestigationRun run, AnalysisStatus status, string? failure, DateTimeOffset now)
    {
        run.Status = status;
        run.Failure = failure;
        run.FinishedUtc = now;
        run.LeaseUntilUtc = null;
        run.Owner = null;
    }

    private async Task<IDbContextTransaction> LockAsync(CancellationToken token)
    {
        var transaction = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, token);
        try
        {
            await db.Database.ExecuteSqlRawAsync("""
                DECLARE @result int;
                EXEC @result = sp_getapplock @Resource = 'OpsPilot.Analysis.Queue', @LockMode = 'Exclusive',
                    @LockOwner = 'Transaction', @LockTimeout = 5000;
                IF @result < 0 THROW 51000, 'AI queue lock unavailable.', 1;
                """, token);
            return transaction;
        }
        catch
        {
            await transaction.DisposeAsync();
            throw;
        }
    }

    private async Task<DateTimeOffset> NowAsync(CancellationToken token) =>
        await db.Database.SqlQueryRaw<DateTimeOffset>("SELECT TODATETIMEOFFSET(SYSUTCDATETIME(), '+00:00') AS [Value]").SingleAsync(token);

    private void Audit(InvestigationRun run, long scope, string action, DateTimeOffset now, long? actor = null) =>
        EfIncidents.Audit(db, actor, scope, run.Id, action, now, "AiInvestigationRun");
}
