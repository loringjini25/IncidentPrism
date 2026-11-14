using OpsPilot.Application.Access;
using OpsPilot.Application.Incidents;
using OpsPilot.Application.Knowledge;
using OpsPilot.Application.Registry;

namespace OpsPilot.Application.Analysis;

public enum AnalysisStatus { Pending, Running, Completed, Failed, Cancelled }
public enum AnalysisAccess { None, Read, Manage }

public sealed class AnalysisSettings
{
    public bool Enabled { get; init; }
    public string Provider { get; init; } = "fixture";
    public string? Model { get; init; }
    public bool AllowBillableCalls { get; init; }
    public bool AllowViewerReports { get; init; }
    public int InputTokens { get; init; } = 8000;
    public int OutputTokens { get; init; } = 1500;
    public int DailyTokens { get; init; } = 95_000;
    public int RequestsPerUserPerHour { get; init; } = 4;
    public int MaxConcurrent { get; init; } = 2;
    public int MaxPending { get; init; } = 32;
    public int TimeoutSeconds { get; init; } = 35;
    public string? PricingVersion { get; init; }
    public decimal? InputUsdPerMillion { get; init; }
    public decimal? OutputUsdPerMillion { get; init; }
    public decimal? DailyUsdLimit { get; init; }
    public int Reservation => InputTokens + OutputTokens;
    public string EffectiveModel => Provider == "fixture" ? "incident-fixture-v1" : Model ?? "";
    public decimal? Estimate(int input, int output) => (input * InputUsdPerMillion + output * OutputUsdPerMillion) / 1_000_000m;
    public bool HasApprovedBudget => DailyUsdLimit is > 0 and <= 10_000 && Estimate(InputTokens, OutputTokens) is { } cost &&
        cost > 0 && cost <= DailyUsdLimit && PricingVersion is { Length: > 0 };

    public bool IsValid => Provider is "fixture" or "openai" &&
        InputTokens is >= 4000 and <= 8000 && OutputTokens is >= 256 and <= 1500 &&
        DailyTokens >= Reservation && DailyTokens <= 10_000_000 &&
        RequestsPerUserPerHour is >= 1 and <= 60 && MaxConcurrent is >= 1 and <= 8 &&
        MaxPending is >= 1 and <= 200 && TimeoutSeconds is >= 5 and <= 60 &&
        (PricingVersion is null && InputUsdPerMillion is null && OutputUsdPerMillion is null ||
         PricingVersion is { Length: > 0 and <= 40 } && InputUsdPerMillion is >= 0 and <= 1000 &&
         OutputUsdPerMillion is >= 0 and <= 1000);
}

public sealed record AnalysisRun(long Id, long IncidentId, AnalysisStatus Status, string Provider, string Model,
    int PromptVersion, int SchemaVersion, DateTimeOffset RequestedUtc, DateTimeOffset? StartedUtc, DateTimeOffset? FinishedUtc,
    int Attempts, string? Failure, int? InputTokens, int? OutputTokens, long? ProviderMs,
    decimal? EstimatedUsd, string? PricingVersion);

public sealed record AnalysisCitation(string Id, string Kind, DateTimeOffset ObservedUtc, string Text,
    long? TimelineId = null, string? EventId = null, string? TraceId = null, long? EvidenceReferenceId = null,
    KnowledgeLink? Knowledge = null, bool SourceUnavailable = false);

public sealed record AnalysisPacket(long IncidentId, DateTimeOffset From,
    DateTimeOffset To, bool HasDiagnosticEvidence, IReadOnlyList<AnalysisCitation> Citations);

public sealed record AnalysisClaim(string Text, string[] Citations);
public sealed record AnalysisHypothesis(string Text, string Confidence, string[] Supporting, string[] Conflicting, string Confirmation);
public sealed record AnalysisReport(long IncidentId, string Outcome, AnalysisClaim Summary, AnalysisClaim[] Facts,
    AnalysisHypothesis[] Hypotheses, AnalysisClaim[] Investigation, AnalysisClaim[] Remediation, string[] Missing);
public sealed record AnalysisResult(AnalysisReport Report, IReadOnlyList<AnalysisCitation> Citations);
public sealed record AnalysisView(bool Available, bool CanRequest, string Provider, IReadOnlyList<AnalysisRun> Runs);
public sealed record AnalysisLease(long Id, long IncidentId, long ScopeId, long RequesterId, Guid Owner,
    string Provider, string Model, int PromptVersion, int SchemaVersion);
public sealed record ProviderReply(string? Json, string? Failure = null, int? InputTokens = null, int? OutputTokens = null);
public sealed record AnalysisCompletion(string? Failure, AnalysisResult? Result = null, ProviderReply? Reply = null, long? ProviderMs = null);

public interface IAnalysisProvider
{
    bool Available { get; }
    Task<ProviderReply> AnalyzeAsync(AnalysisPacket packet, CancellationToken token);
}

public interface IAnalysisStore
{
    Task<AnalysisAccess> AccessAsync(long user, long scope, long incident, CancellationToken token);
    Task<IReadOnlyList<AnalysisCitation>> TimelineAsync(AnalysisLease lease, CancellationToken token);
    Task<IReadOnlyList<EvidenceItem>> EvidenceAsync(AnalysisLease lease, CancellationToken token);
    Task<AnalysisRun?> FindRequestAsync(long user, long incident, Guid key, CancellationToken token);
    Task<AnalysisRun> EnqueueAsync(long scope, long incident, long user, Guid key, AnalysisSettings options, CancellationToken token);
    Task<IReadOnlyList<AnalysisRun>> ListAsync(long scope, long incident, bool completedOnly, long before, CancellationToken token);
    Task<AnalysisRun?> GetAsync(long scope, long incident, long run, CancellationToken token);
    Task<AnalysisResult?> ResultAsync(long scope, long incident, long run, CancellationToken token);
    Task CancelAsync(long scope, long incident, long run, RegistryActor actor, CancellationToken token);
    Task<AnalysisLease?> ClaimAsync(AnalysisSettings options, CancellationToken token);
    Task<string?> ReserveAsync(AnalysisLease lease, AnalysisSettings options, CancellationToken token);
    Task FinishAsync(AnalysisLease lease, AnalysisCompletion result, AnalysisSettings options, CancellationToken token);
}

public sealed class AnalysisRequestException(int status, string message) : Exception(message)
{
    public int Status { get; } = status;
}

public sealed class AnalysisManagement(ICurrentRegistryActor current, IAnalysisStore store, IAnalysisProvider provider,
    AnalysisSettings options)
{
    public async Task<AnalysisView> ListAsync(long scope, long incident, long before, CancellationToken token)
    {
        if (before < 0) throw new AnalysisRequestException(400, "Use a positive run ID for the history cursor.");
        var (_, access) = await AuthorizeAsync(scope, incident, false, token, history: true);
        return new(provider.Available, access == AnalysisAccess.Manage && provider.Available, options.Provider,
            access == AnalysisAccess.Read && !options.AllowViewerReports ? [] :
                await store.ListAsync(scope, incident, access == AnalysisAccess.Read, before, token));
    }

    public async Task<AnalysisRun> RequestAsync(long scope, long incident, Guid key, CancellationToken token)
    {
        var (actor, _) = await AuthorizeAsync(scope, incident, true, token);
        if (key == Guid.Empty) throw new AnalysisRequestException(400, "Supply a non-empty idempotency key.");
        var existing = await store.FindRequestAsync(actor.UserId, incident, key, token);
        if (existing is not null) return existing;
        if (!provider.Available) throw new AnalysisRequestException(503, "AI analysis is unavailable.");
        return await store.EnqueueAsync(scope, incident, actor.UserId, key, options, token);
    }

    public async Task<AnalysisRun> GetAsync(long scope, long incident, long run, CancellationToken token)
    {
        var (_, access) = await AuthorizeAsync(scope, incident, false, token);
        var found = await store.GetAsync(scope, incident, run, token);
        if (found is null || access == AnalysisAccess.Read && found.Status != AnalysisStatus.Completed) throw Missing();
        return found;
    }

    public async Task<AnalysisResult> ResultAsync(long scope, long incident, long run, CancellationToken token)
    {
        var found = await GetAsync(scope, incident, run, token);
        if (found.Status != AnalysisStatus.Completed) throw new AnalysisRequestException(409, "The run has no completed report.");
        var result = await store.ResultAsync(scope, incident, run, token) ?? throw Missing();
        await AuthorizeAsync(scope, incident, false, token);
        return result;
    }

    public async Task CancelAsync(long scope, long incident, long run, CancellationToken token)
    {
        var (actor, _) = await AuthorizeAsync(scope, incident, true, token);
        await store.CancelAsync(scope, incident, run, actor, token);
    }

    private async Task<(RegistryActor, AnalysisAccess)> AuthorizeAsync(long scope, long incident, bool manage, CancellationToken token,
        bool history = false)
    {
        var actor = await current.GetAsync(token) ?? throw Missing();
        var access = await store.AccessAsync(actor.UserId, scope, incident, token);
        if (access == AnalysisAccess.None) throw Missing();
        if (access == AnalysisAccess.Read && (manage || !history && !options.AllowViewerReports))
            throw new AnalysisRequestException(403, "AI analysis requires incident management access.");
        return (actor, access);
    }

    public static RegistryException Missing() => new(RegistryFailure.NotFound, "Incident or analysis run not found.");
}
