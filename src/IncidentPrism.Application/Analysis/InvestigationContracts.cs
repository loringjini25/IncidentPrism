using System.Text.Json;

namespace IncidentPrism.Application.Analysis;

public sealed record ToolProposal(string Name, string Arguments, string CallId = "");
public sealed record ToolTurn(ToolProposal Proposal, string Outcome, IReadOnlyList<AnalysisCitation> Evidence);
public sealed record InvestigationReply(ProviderReply Reply, ToolProposal? Proposal = null);
public sealed record InvestigationTurn(AnalysisPacket Packet, string Intent, IReadOnlyList<ToolTurn> History,
    bool Final, int InputBudget, int OutputBudget);
public sealed record ToolActivity(int Sequence, string Tool, int Version, string Status, DateTimeOffset StartedUtc,
    DateTimeOffset? FinishedUtc, string? Failure, string Arguments, int EvidenceCount, IReadOnlyList<string>? Observations = null);
public sealed record RelatedResolution(long Id, DateTimeOffset ResolvedUtc);

public interface IInvestigationProvider
{
    Task<InvestigationReply> NextAsync(InvestigationTurn turn, CancellationToken token);
}

public interface IInvestigationStore
{
    Task<bool> ProviderRequestAsync(AnalysisLease lease, int max, CancellationToken token);
    Task<int?> BeginAsync(AnalysisLease lease, string tool, string arguments, int max, CancellationToken token);
    Task<bool> EndAsync(AnalysisLease lease, int sequence, string outcome, int evidenceCount, CancellationToken token);
    Task<bool> EndAsync(AnalysisLease lease, int sequence, string outcome, IReadOnlyList<AnalysisCitation> evidence, CancellationToken token);
    Task<IReadOnlyList<ToolActivity>> ActivityAsync(long run, CancellationToken token);
    Task<IReadOnlyList<RelatedResolution>> RelatedAsync(AnalysisLease lease, DateTimeOffset from, DateTimeOffset to, int count, CancellationToken token);
}

public static class InvestigationTools
{
    public const int PromptVersion = 2;
    public const string Trace = "incident_trace";
    public const string Stats = "failure_statistics";
    public const string History = "related_incidents";
    public const string Runbooks = "approved_runbooks";
    public const int Version = 1;
    public sealed record Tool(string Name, string Description, string Argument, int Min, int Max);
    public static readonly IReadOnlyList<Tool> Registry =
    [
        new(Trace, "Inspect an incident-linked trace by its baseline evidence ordinal.", "reference", 1, 16),
        new(Stats, "Count canonical distinct failures for the current incident category before the incident window end.", "minutes", 1, 30),
        new(History, "Find resolved same-category and same-service incidents before this incident.", "days", 1, 90),
        new(Runbooks, "Find approved same-scope runbooks for the trusted incident category.", "limit", 1, 3)
    ];

    public static (Tool Tool, int Value)? Parse(ToolProposal proposal)
    {
        var tool = Registry.FirstOrDefault(item => item.Name == proposal.Name);
        if (tool is null || proposal.Arguments.Length is < 2 or > 256) return null;
        try
        {
            using var doc = JsonDocument.Parse(proposal.Arguments, new JsonDocumentOptions { MaxDepth = 3 });
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return null;
            var args = doc.RootElement.EnumerateObject().ToArray();
            if (args.Length != 1 || args[0].Name != tool.Argument || args[0].Value.ValueKind != JsonValueKind.Number ||
                !args[0].Value.TryGetInt32(out var value) || value < tool.Min || value > tool.Max) return null;
            return (tool, value);
        }
        catch (JsonException) { return null; }
    }

    public static string Intent(string? question)
    {
        if (string.IsNullOrWhiteSpace(question)) return "general";
        var words = question.ToLowerInvariant();
        if (words.Contains("runbook")) return "runbooks";
        if (words.Contains("histor") || words.Contains("similar")) return "history";
        if (words.Contains("trace") || words.Contains("dependency")) return "trace";
        if (words.Contains("count") || words.Contains("statistic")) return "statistics";
        if (words.Contains("contradict") || words.Contains("conflict")) return "conflicting evidence";
        if (words.Contains("next")) return "next steps";
        return "general";
    }
}
