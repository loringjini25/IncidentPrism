using OpsPilot.Application.Incidents;
using OpsPilot.Application.Knowledge;
using OpsPilot.Application.Telemetry;

namespace OpsPilot.Application.Analysis;

public sealed class InvestigationDiagnostics(IAnalysisStore analysis, IInvestigationStore store, IIncidentStore incidents,
    ITelemetryStore telemetry, IKnowledgeStore knowledge)
{
    public async Task<IReadOnlyList<AnalysisCitation>> ReadAsync(AnalysisLease lease, AnalysisPacket baseline,
        InvestigationTools.Tool tool, int value, CancellationToken token)
    {
        await AuthorizeAsync(lease, token);
        var incident = (await incidents.GetAsync(lease.ScopeId, lease.IncidentId, true, token)).Incident;
        var result = tool.Name switch
        {
            InvestigationTools.Trace => await TraceAsync(lease, baseline, value, token),
            InvestigationTools.Stats => await StatisticsAsync(lease, baseline, incident.Rule, value, token),
            InvestigationTools.History => await HistoryAsync(lease, incident, value, token),
            InvestigationTools.Runbooks when lease.Provider == "fixture" => await RunbooksAsync(lease, incident.Rule, value, token),
            _ => throw new InvestigationDeniedException()
        };
        await AuthorizeAsync(lease, token);
        return result;
    }

    public async Task AuthorizeAsync(AnalysisLease lease, CancellationToken token)
    {
        if (await analysis.AccessAsync(lease.RequesterId, lease.ScopeId, lease.IncidentId, token) != AnalysisAccess.Manage)
            throw AnalysisManagement.Missing();
    }

    private async Task<IReadOnlyList<AnalysisCitation>> TraceAsync(AnalysisLease lease, AnalysisPacket baseline,
        int value, CancellationToken token)
    {
        var link = baseline.Citations.ElementAtOrDefault(value - 1);
        if (link?.EvidenceReferenceId is not { } evidence || !AnalysisPrivacy.TraceId(link.TraceId))
            throw new InvestigationDeniedException();
        var sources = await analysis.EvidenceAsync(lease, token);
        if (!sources.Any(item => item.Id == evidence && item.SourceScopeId == lease.ScopeId &&
                string.Equals(item.TraceId, link.TraceId, StringComparison.OrdinalIgnoreCase)))
            throw new InvestigationDeniedException();

        var page = await telemetry.SearchAsync(lease.ScopeId, TelemetrySignal.Spans, new(
            From: link.ObservedUtc.AddMinutes(-2), To: link.ObservedUtc.AddMinutes(2), TraceId: link.TraceId, Limit: 24), null, token);
        var spans = page.Items.Where(item => item.TraceId == link.TraceId && item.Start is not null && item.ServiceId > 0).ToArray();
        if (spans.Length == 0) return [];
        var errors = spans.Count(item => item.Properties.GetValueOrDefault("opspilot.span.status") == "Error" ||
            item.Properties.GetValueOrDefault("http.response.status_code") == "500" || item.Severity == "Error");
        return [new("", "Trace", link.ObservedUtc,
            $"Trace sample includes {spans.Length} spans across {spans.Select(item => item.ServiceId).Distinct().Count()} registered services; {errors} sampled spans showed an error indicator.",
            TraceId: link.TraceId, EvidenceReferenceId: evidence)];
    }

    private async Task<IReadOnlyList<AnalysisCitation>> StatisticsAsync(AnalysisLease lease, AnalysisPacket baseline,
        RuleCode? rule, int minutes, CancellationToken token)
    {
        if (rule is null) return [];
        var end = baseline.To.AddSeconds(1);
        var start = end.AddMinutes(-minutes);
        var evaluator = new DetectionEvaluator(telemetry);
        var records = await evaluator.ReadAsync(new(lease.ScopeId, rule.Value, "", 0, 1, start), start, end, 3, token);
        var unique = records.DistinctBy(item => item.Key).ToArray();
        return [new("", "Statistics", end, $"The scoped {minutes}-minute window ending {end:yyyy-MM-dd HH:mm:ss} UTC contained {unique.Length} distinct {Category(rule)} records across {unique.Select(item => item.Evidence.ServiceId).Distinct().Count()} registered services.")];
    }

    private async Task<IReadOnlyList<AnalysisCitation>> HistoryAsync(AnalysisLease lease, IncidentItem incident,
        int days, CancellationToken token)
    {
        var rows = await store.RelatedAsync(lease, incident.OpenedUtc.AddDays(-days), incident.OpenedUtc, 3, token);
        return rows.Select(item => new AnalysisCitation("", "RelatedIncident", item.ResolvedUtc,
            "A previously resolved incident matched the current failure category and registered service.",
            HistoricalIncidentId: item.Id)).ToArray();
    }

    private async Task<IReadOnlyList<AnalysisCitation>> RunbooksAsync(AnalysisLease lease, RuleCode? rule, int count, CancellationToken token)
    {
        if (rule is null) return [];
        var hits = await knowledge.SearchAsync(lease.RequesterId, lease.ScopeId, Category(rule), KnowledgeType.Runbook,
            count, lease.IncidentId, true, token);
        return hits.Select(hit => new AnalysisCitation("", "Knowledge", hit.PublishedUtc, hit.Excerpt,
            Knowledge: new(hit.DocumentId, hit.VersionId, hit.ChunkId))).ToArray();
    }

    private static string Category(RuleCode? rule) => rule switch
    {
        RuleCode.Http500 => "HTTP 500", RuleCode.SqlTimeout => "SQL command timeout",
        RuleCode.DatabaseConnection => "database connection failure", _ => "application failure"
    };
}

public sealed class InvestigationDeniedException : Exception;
