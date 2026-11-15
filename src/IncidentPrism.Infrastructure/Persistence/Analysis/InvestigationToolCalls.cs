using Microsoft.EntityFrameworkCore;
using System.Text.Json;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using IncidentPrism.Application.Analysis;
using IncidentPrism.Application.Incidents;
using IncidentPrism.Infrastructure.Persistence.Incidents;

namespace IncidentPrism.Infrastructure.Persistence.Analysis;

internal sealed class InvestigationToolCall
{
    public long RunId { get; init; }
    public int Sequence { get; init; }
    public required string Tool { get; init; }
    public int Version { get; init; }
    public required string Arguments { get; init; }
    public string Status { get; set; } = "running";
    public DateTimeOffset StartedUtc { get; init; }
    public DateTimeOffset? FinishedUtc { get; set; }
    public string? Failure { get; set; }
    public int EvidenceCount { get; set; }
    public string? Observations { get; set; }
}

internal sealed class ToolCallConfiguration : IEntityTypeConfiguration<InvestigationToolCall>
{
    public void Configure(EntityTypeBuilder<InvestigationToolCall> entity)
    {
        entity.ToTable("InvestigationToolCalls", table => table.HasCheckConstraint("CK_InvestigationToolCalls_Sequence",
            "[Sequence] BETWEEN 1 AND 6 AND [EvidenceCount] BETWEEN 0 AND 3"));
        entity.HasKey(item => new { item.RunId, item.Sequence });
        entity.HasOne<InvestigationRun>().WithMany().HasForeignKey(item => item.RunId).OnDelete(DeleteBehavior.NoAction);
        entity.Property(item => item.Tool).HasMaxLength(40);
        entity.Property(item => item.Arguments).HasMaxLength(40);
        entity.Property(item => item.Status).HasMaxLength(16);
        entity.Property(item => item.Failure).HasMaxLength(40);
        entity.Property(item => item.Observations).HasMaxLength(1400);
    }
}

internal sealed partial class EfAnalysisStore
{
    private DbSet<InvestigationToolCall> Calls => db.Set<InvestigationToolCall>();

    public async Task<bool> ProviderRequestAsync(AnalysisLease lease, int max, CancellationToken token)
    {
        db.ChangeTracker.Clear();
        await using var transaction = await LockAsync(token);
        var now = await NowAsync(token);
        var run = await OwnedAsync(lease, now, token);
        if (run is not { Investigation: true, ReservedUtc: not null } || run.ProviderRequests >= max) return false;
        if (await AccessAsync(lease.RequesterId, lease.ScopeId, lease.IncidentId, token) != AnalysisAccess.Manage)
            throw AnalysisManagement.Missing();
        run.ProviderRequests++;
        await db.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
        return true;
    }

    public async Task<int?> BeginAsync(AnalysisLease lease, string tool, string arguments, int max, CancellationToken token)
    {
        db.ChangeTracker.Clear();
        await using var transaction = await LockAsync(token);
        var now = await NowAsync(token);
        var run = await OwnedAsync(lease, now, token);
        if (run is not { Investigation: true, ReservedUtc: not null }) return null;
        var sequence = (await Calls.Where(item => item.RunId == run.Id).MaxAsync(item => (int?)item.Sequence, token) ?? 0) + 1;
        if (sequence > max) return null;
        var call = new InvestigationToolCall
        {
            RunId = run.Id, Sequence = sequence, Tool = tool, Version = InvestigationTools.Version,
            Arguments = arguments, StartedUtc = now
        };
        Calls.Add(call);
        Audit(run, lease.ScopeId, "InvestigationToolSelected", now);
        await db.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
        return sequence;
    }

    public Task<bool> EndAsync(AnalysisLease lease, int sequence, string outcome, int evidenceCount, CancellationToken token) =>
        EndCoreAsync(lease, sequence, outcome, evidenceCount, null, token);

    public Task<bool> EndAsync(AnalysisLease lease, int sequence, string outcome, IReadOnlyList<AnalysisCitation> evidence,
        CancellationToken token) =>
        EndCoreAsync(lease, sequence, outcome, evidence.Count, JsonSerializer.Serialize(evidence
            .Where(item => item.Kind is "Statistics" or "Trace").Select(item => item.Text)), token);

    private async Task<bool> EndCoreAsync(AnalysisLease lease, int sequence, string outcome, int evidenceCount,
        string? observations, CancellationToken token)
    {
        db.ChangeTracker.Clear();
        await using var transaction = await LockAsync(token);
        var now = await NowAsync(token);
        var run = await OwnedAsync(lease, now, token);
        if (run is null) return false;
        var call = await Calls.SingleOrDefaultAsync(item => item.RunId == run.Id && item.Sequence == sequence && item.FinishedUtc == null, token);
        if (call is null) return false;
        var allowed = await AccessAsync(lease.RequesterId, lease.ScopeId, lease.IncidentId, token) == AnalysisAccess.Manage;
        SetOutcome(call, allowed ? outcome : "access_revoked", allowed ? evidenceCount : 0, now);
        if (call.Status == "succeeded") call.Observations = observations;
        if (call.Status == "succeeded") Audit(run, lease.ScopeId, "InvestigationToolAuthorized", now);
        Audit(run, lease.ScopeId, call.Status switch
        {
            "succeeded" => "InvestigationToolExecuted",
            "denied" => "InvestigationToolDenied",
            _ => "InvestigationToolFailed"
        }, now);
        await db.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
        if (!allowed) throw AnalysisManagement.Missing();
        return true;
    }

    private async Task CloseCallsAsync(InvestigationRun run, long scope, DateTimeOffset now, string failure, CancellationToken token)
    {
        var pending = await Calls.Where(item => item.RunId == run.Id && item.FinishedUtc == null).ToListAsync(token);
        foreach (var call in pending)
        {
            SetOutcome(call, failure, 0, now);
            Audit(run, scope, "InvestigationToolFailed", now);
        }
    }

    private static void SetOutcome(InvestigationToolCall call, string outcome, int evidenceCount, DateTimeOffset now)
    {
        call.Status = outcome switch
        {
            "succeeded" => "succeeded",
            "invalid_tool_arguments" or "duplicate_tool_request" or "resource_denied" or "access_revoked" => "denied",
            _ => "failed"
        };
        call.Failure = outcome == "succeeded" ? null : outcome;
        call.EvidenceCount = evidenceCount;
        call.FinishedUtc = now;
    }

    public async Task<IReadOnlyList<ToolActivity>> ActivityAsync(long run, CancellationToken token)
    {
        var rows = await Calls.AsNoTracking().Where(item => item.RunId == run).OrderBy(item => item.Sequence).ToListAsync(token);
        return rows.Select(item => new ToolActivity(item.Sequence, item.Tool, item.Version, item.Status, item.StartedUtc, item.FinishedUtc,
            item.Failure, item.Arguments, item.EvidenceCount,
            item.Observations is null ? null : JsonSerializer.Deserialize<string[]>(item.Observations))).ToArray();
    }

    public async Task<IReadOnlyList<RelatedResolution>> RelatedAsync(AnalysisLease lease, DateTimeOffset from, DateTimeOffset to,
        int count, CancellationToken token)
    {
        var incident = await db.Set<Incident>().AsNoTracking().SingleAsync(item => item.Id == lease.IncidentId &&
            item.ScopeId == lease.ScopeId, token);
        if (incident.Rule is null || incident.ServiceId is null) return [];
        return await db.Set<Incident>().Where(item => item.Id != incident.Id && item.ScopeId == lease.ScopeId &&
                item.ServiceId == incident.ServiceId && item.Rule == incident.Rule && item.Status == IncidentStatus.Resolved &&
                item.ResolvedUtc >= from && item.ResolvedUtc < to)
            .OrderByDescending(item => item.ResolvedUtc).ThenBy(item => item.Id).Take(count)
            .Select(item => new RelatedResolution(item.Id, item.ResolvedUtc!.Value)).ToListAsync(token);
    }
}
