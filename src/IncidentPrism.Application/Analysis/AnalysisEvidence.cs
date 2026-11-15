using System.Text.Json;
using IncidentPrism.Application.Incidents;
using IncidentPrism.Application.Knowledge;
using IncidentPrism.Application.Telemetry;

namespace IncidentPrism.Application.Analysis;

public sealed class AnalysisEvidence(IIncidentStore incidents, IAnalysisStore store, ITelemetryStore telemetry,
    IKnowledgeStore knowledge, TimeProvider clock)
{
    public async Task<AnalysisPacket> CollectAsync(AnalysisLease lease, int inputTokens, CancellationToken token)
    {
        await RequireAccessAsync(lease, token);
        var detail = await incidents.GetAsync(lease.ScopeId, lease.IncidentId, true, token);
        var incident = detail.Incident;
        var links = await store.EvidenceAsync(lease, token);
        var now = clock.GetUtcNow();
        var windowEnd = incident.UpdatedUtc < now ? incident.UpdatedUtc : now;
        var windowStart = incident.OpenedUtc < windowEnd ? incident.OpenedUtc : windowEnd.AddHours(-1);
        var selected = links.Where(item => item.SourceScopeId == lease.ScopeId && item.ObservedUtc <= now
                && item.Signal == "Log" &&
                (item.Provider == "Seq" && AnalysisPrivacy.EventId(item.SourceId) ||
                    lease.Provider == "fixture" && item.Provider == SqlLogIdentity.Provider &&
                    SqlLogIdentity.TryParse(item.SourceId, out _, out _)))
            .OrderByDescending(item => item.ObservedUtc).ThenBy(item => item.Id).Take(5).ToArray();
        if (selected.Length > 0)
        {
            var first = selected.Min(item => item.ObservedUtc).AddMinutes(-1);
            var last = selected.Max(item => item.ObservedUtc);
            if (first < windowStart) windowStart = first;
            if (last > windowEnd) windowEnd = last;
        }
        var citations = new List<AnalysisCitation>
        {
            new("", "Incident", incident.OpenedUtc,
                $"Incident category {Category(incident.Rule)}. Severity {incident.Severity}. Status {incident.Status}.")
        };
        var traceIds = new HashSet<string>(StringComparer.Ordinal);
        var unavailable = false;
        foreach (var link in selected)
        {
            await RequireAccessAsync(lease, token);
            if (link.Provider == SqlLogIdentity.Provider)
            {
                citations.Add(new("", "Log", link.ObservedUtc,
                    "A confirmed Error-level record from the registered SQL log source contributed to this incident.",
                    EventId: link.SourceId, EvidenceReferenceId: link.Id));
                continue;
            }
            var query = new TelemetryQuery(From: link.ObservedUtc.AddMinutes(-1), To: link.ObservedUtc.AddMinutes(1), Limit: 1);
            try
            {
                var logs = await telemetry.SearchAsync(lease.ScopeId, TelemetrySignal.Logs, query, link.SourceId, token);
                var record = logs.Items.FirstOrDefault(item => item.Id == link.SourceId);
                if (record is null) continue;
                var trace = AnalysisPrivacy.TraceId(record.TraceId) ? record.TraceId : null;
                citations.Add(new("", "Log", record.Timestamp, AnalysisPrivacy.LogText(record), EventId: record.Id,
                    TraceId: trace, EvidenceReferenceId: link.Id));
                if (trace is null || traceIds.Count >= 2 || !traceIds.Add(trace)) continue;
                await RequireAccessAsync(lease, token);
                var spans = await telemetry.SearchAsync(lease.ScopeId, TelemetrySignal.Spans, query with { TraceId = trace, Limit = 12 }, null, token);
                var correlated = spans.Items.Where(item => item.TraceId == trace && item.Start is not null).ToArray();
                if (correlated.Length > 0)
                    citations.Add(new("", "Trace", record.Timestamp,
                        $"The query returned {correlated.Length} correlated spans across {correlated.Select(item => item.ServiceId).Distinct().Count()} registered services.",
                        TraceId: trace, EvidenceReferenceId: link.Id));
            }
            catch (TelemetryUnavailableException)
            {
                unavailable = true;
                break;
            }
        }
        if (selected.Length > 0 && (unavailable || citations.All(item => item.Kind != "Log")))
            citations.Add(new("", "Incident", incident.UpdatedUtc, "Some linked telemetry is unavailable in the queried window."));
        await RequireAccessAsync(lease, token);
        if (!lease.Investigation && lease.Provider == "fixture" && incident.Rule is not null)
        {
            var query = Category(incident.Rule) + " " + string.Join(' ', citations.Where(item => item.Kind == "Log")
                .Select(item => item.Text).Distinct().Take(2));
            var hits = await knowledge.SearchAsync(lease.RequesterId, lease.ScopeId, query, null, 3, lease.IncidentId, true, token);
            citations.AddRange(hits.Select(hit => new AnalysisCitation("", "Knowledge", hit.PublishedUtc, hit.Excerpt,
                Knowledge: new(hit.DocumentId, hit.VersionId, hit.ChunkId))));
        }
        citations.AddRange(await store.TimelineAsync(lease, token));

        // Scope labels remain server-side. Aliases keep customer and infrastructure names out of the prompt.
        var packet = new AnalysisPacket(lease.IncidentId, windowStart, windowEnd, false, []);
        return AnalysisPrivacy.Bound(packet, citations, inputTokens);
    }

    public async Task RequireAccessAsync(AnalysisLease lease, CancellationToken token)
    {
        if (await store.AccessAsync(lease.RequesterId, lease.ScopeId, lease.IncidentId, token) != AnalysisAccess.Manage)
            throw AnalysisManagement.Missing();
    }

    private static string Category(RuleCode? rule) => rule switch
    {
        RuleCode.Http500 => "HTTP 500",
        RuleCode.SqlTimeout => "SQL command timeout",
        RuleCode.DatabaseConnection => "database connection failure",
        RuleCode.ApplicationLogError => "application log error",
        _ => "manually reported"
    };
}

public static class AnalysisPrivacy
{
    private static readonly HashSet<string> Exceptions = new(StringComparer.Ordinal)
    {
        "System.TimeoutException", "System.InvalidOperationException", "System.Net.Http.HttpRequestException",
        "Microsoft.Data.SqlClient.SqlException", "System.Data.SqlClient.SqlException", "System.OperationCanceledException"
    };

    public static bool EventId(string? value) => value is { Length: > 6 and <= 100 } &&
        value.StartsWith("event-", StringComparison.Ordinal) && value.AsSpan(6).ContainsOnlyHex();
    public static bool TraceId(string? value) => value is { Length: 32 } &&
        value.AsSpan().ContainsOnlyHex() && value.Any(item => item != '0');

    public static string LogText(TelemetryEvent log)
    {
        var failure = log.Properties.GetValueOrDefault("opspilot.failure") switch
        {
            "http-500" when log.Properties.GetValueOrDefault("http.response.status_code") == "500" => "A canonical log recorded HTTP status 500.",
            "sql-timeout" => "A canonical log classified a SQL command timeout.",
            "database-connection" => "A canonical log classified a database connection failure.",
            _ => "A linked application log was recorded."
        };
        var exception = log.Properties.GetValueOrDefault("exception.type");
        var observation = exception is not null && Exceptions.Contains(exception) ? $"{failure} Exception type: {exception}." : failure;
        return log.Properties.GetValueOrDefault("opspilot.operation") switch
        {
            "work" => $"{observation} Operation alias: work.",
            "primary-db" => $"{observation} Operation alias: primary-db.",
            "report-db" => $"{observation} Operation alias: report-db.",
            _ => observation
        };
    }

    public static AnalysisPacket Bound(AnalysisPacket packet, IEnumerable<AnalysisCitation> citations, int inputTokens, int max = 16)
    {
        var result = packet with { Citations = [], HasDiagnosticEvidence = false };
        // UTF-8 byte count conservatively bounds byte-level tokenization. Reserve space for schema, instructions, and framing.
        foreach (var source in citations.Take(max))
        {
            var next = result with
            {
                Citations = [.. result.Citations, source with { Id = $"E{result.Citations.Count + 1}" }],
                HasDiagnosticEvidence = result.HasDiagnosticEvidence || source.Kind is "Log" or "Trace" or "Statistics"
            };
            if (ModelInput(next).Length > inputTokens - 3000) break;
            result = next;
        }
        return result;
    }

    public static byte[] ModelInput(AnalysisPacket packet) => JsonSerializer.SerializeToUtf8Bytes(new
    {
        incidentId = packet.IncidentId, application = "Affected application", environment = "Affected environment",
        from = packet.From, to = packet.To, hasDiagnosticEvidence = packet.HasDiagnosticEvidence,
        evidence = packet.Citations.Select(item => new { id = item.Id, type = item.Kind, utc = item.ObservedUtc, observation = item.Text })
    });

    private static bool ContainsOnlyHex(this ReadOnlySpan<char> value)
    {
        foreach (var character in value)
            if (!Uri.IsHexDigit(character)) return false;
        return true;
    }
}
