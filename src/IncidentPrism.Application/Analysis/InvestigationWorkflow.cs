using System.Text.Json;
using IncidentPrism.Application.Registry;
using IncidentPrism.Application.Telemetry;
using IncidentPrism.Application.Incidents;

namespace IncidentPrism.Application.Analysis;

public sealed class InvestigationWorkflow(IInvestigationProvider provider, IInvestigationStore store,
    InvestigationDiagnostics diagnostics, AnalysisSettings options, TimeProvider clock)
{
    public async Task<AnalysisCompletion> ExecuteAsync(AnalysisLease lease, AnalysisPacket baseline, CancellationToken token)
    {
        var turns = new List<ToolTurn>();
        var seen = new HashSet<(string, int)>();
        var input = 0;
        var output = 0;
        var uncertain = false;
        var requestInFlight = false;
        var total = clock.GetTimestamp();
        var initial = baseline.Citations.Take(Math.Max(2, options.InvestigationEvidence - 6)).ToArray();
        baseline = AnalysisPrivacy.Bound(baseline, initial, options.InputTokens, options.InvestigationEvidence);
        var packet = baseline;
        try
        {
            for (var request = 0; request < options.InvestigationRequests; request++)
            {
                await diagnostics.AuthorizeAsync(lease, token);
                var final = turns.Count >= options.InvestigationTools || request == options.InvestigationRequests - 1;
                var inputLimit = Math.Min(options.InputTokens, options.InvestigationInputTokens - input);
                var outputRemaining = options.OutputTokens - output;
                var outputLimit = final ? outputRemaining : Math.Min(outputRemaining - 128, 180);
                if (inputLimit < 1000 || outputLimit < 32) return Complete("investigation_budget_exhausted");
                if (!await store.ProviderRequestAsync(lease, options.InvestigationRequests, token)) return Complete("lease_lost");

                using var call = CancellationTokenSource.CreateLinkedTokenSource(token);
                call.CancelAfter(TimeSpan.FromSeconds(options.TimeoutSeconds));
                requestInFlight = true;
                var next = await provider.NextAsync(new(packet, InvestigationTools.Intent(lease.Question), turns,
                    final, inputLimit, outputLimit), call.Token);
                requestInFlight = false;
                if (next.Reply.InputTokens is { } usedInput && next.Reply.OutputTokens is { } usedOutput)
                {
                    if (usedInput is < 0 or > 1_000_000 || usedOutput is < 0 or > 1_000_000)
                    {
                        uncertain = true;
                        return Complete("invalid_provider_response");
                    }
                    input += usedInput;
                    output += usedOutput;
                    if (usedInput > inputLimit || usedOutput > outputLimit) return Complete("token_limit");
                }
                else if (lease.Provider == "openai") uncertain = true;

                if (next.Reply.Failure is { } failure) return Complete(failure);
                if (next.Proposal is null)
                {
                    var result = AnalysisOutput.Validate(next.Reply.Json, packet);
                    return Complete(result is null ? "invalid_output" : null, result);
                }
                if (final) return Complete("investigation_budget_exhausted");

                var parsed = InvestigationTools.Parse(next.Proposal);
                var sequence = await store.BeginAsync(lease, parsed?.Tool.Name ?? "unknown",
                    parsed is { } args ? $"{args.Tool.Argument}={args.Value}" : "invalid arguments", options.InvestigationTools, token);
                if (sequence is null) return Complete("investigation_budget_exhausted");
                if (parsed is not { } valid || !seen.Add((valid.Tool.Name, valid.Value)) ||
                    next.Proposal.CallId.Length > 0 && turns.Any(item => item.Proposal.CallId == next.Proposal.CallId))
                {
                    var reason = parsed is null ? "invalid_tool_arguments" : "duplicate_tool_request";
                    await store.EndAsync(lease, sequence.Value, reason, 0, token);
                    return Complete(reason);
                }

                var outcome = "succeeded";
                IReadOnlyList<AnalysisCitation> evidence;
                try
                {
                    using var diagnostic = CancellationTokenSource.CreateLinkedTokenSource(token);
                    diagnostic.CancelAfter(TimeSpan.FromSeconds(12));
                    evidence = await diagnostics.ReadAsync(lease, baseline, valid.Tool, valid.Value, diagnostic.Token);
                    evidence = Fit(evidence, options.InvestigationResultBytes);
                }
                catch (InvestigationDeniedException) { outcome = "resource_denied"; evidence = []; }
                catch (RegistryException) { outcome = "access_revoked"; evidence = []; }
                catch (IncompleteDetectionSliceException) { outcome = "incomplete_sample"; evidence = []; }
                catch (Exception error) when (!token.IsCancellationRequested &&
                    error is OperationCanceledException or TelemetryUnavailableException)
                { outcome = "diagnostic_unavailable"; evidence = []; }

                if (!await store.EndAsync(lease, sequence.Value, outcome, evidence, token)) return Complete("lease_lost");
                if (outcome is "access_revoked" or "resource_denied") return Complete(outcome);
                turns.Add(new(next.Proposal, outcome, evidence.Select(item => item with { ToolSequence = sequence.Value }).ToArray()));
                packet = AnalysisPrivacy.Bound(baseline, baseline.Citations.Concat(turns.SelectMany(turn => turn.Evidence)),
                    options.InputTokens, options.InvestigationEvidence);
            }
            return Complete("investigation_budget_exhausted");
        }
        catch (RegistryException) { return Complete("access_revoked"); }
        catch (OperationCanceledException)
        {
            if (requestInFlight && lease.Provider == "openai") uncertain = true;
            return Complete(requestInFlight ? "provider_outcome_unknown" : "investigation_timeout");
        }

        AnalysisCompletion Complete(string? failure, AnalysisResult? result = null) =>
            new(failure, result, new(null, failure, uncertain ? null : input, uncertain ? null : output),
                (long)clock.GetElapsedTime(total).TotalMilliseconds);
    }

    private static IReadOnlyList<AnalysisCitation> Fit(IReadOnlyList<AnalysisCitation> evidence, int limit)
    {
        var selected = new List<AnalysisCitation>();
        foreach (var item in evidence)
        {
            selected.Add(item);
            if (JsonSerializer.SerializeToUtf8Bytes(selected).Length <= limit) continue;
            selected.RemoveAt(selected.Count - 1);
            break;
        }
        return selected;
    }
}

public sealed class FixtureInvestigationProvider : IInvestigationProvider
{
    public Task<InvestigationReply> NextAsync(InvestigationTurn turn, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var trace = turn.Packet.Citations.FirstOrDefault(item => item.TraceId is not null && item.EvidenceReferenceId is not null);
        (string Name, string Argument)[] plan = turn.Intent switch
        {
            "history" => [(InvestigationTools.History, "{\"days\":90}")],
            "runbooks" => [(InvestigationTools.Runbooks, "{\"limit\":3}")],
            "statistics" => [(InvestigationTools.Stats, "{\"minutes\":10}")],
            "trace" => trace is null ? [] : [(InvestigationTools.Trace, "{\"reference\":" + trace.Id[1..] + "}")],
            _ => trace is null
                ? [(InvestigationTools.Stats, "{\"minutes\":10}"), (InvestigationTools.History, "{\"days\":90}"), (InvestigationTools.Runbooks, "{\"limit\":3}")]
                : [(InvestigationTools.Stats, "{\"minutes\":10}"), (InvestigationTools.Trace, "{\"reference\":" + trace.Id[1..] + "}"),
                    (InvestigationTools.History, "{\"days\":90}"), (InvestigationTools.Runbooks, "{\"limit\":3}")]
        };
        if (!turn.Final && turn.History.Count < plan.Length)
        {
            var step = plan[turn.History.Count];
            return Task.FromResult(new InvestigationReply(new(null), new(step.Name, step.Argument)));
        }

        var packet = turn.Packet;
        var facts = packet.Citations.Where(item => item.Kind is "Log" or "Trace" or "Statistics")
            .OrderByDescending(item => item.Kind == "Statistics" || item.Text.StartsWith("Trace sample", StringComparison.Ordinal))
            .Take(6).Select(item => new AnalysisClaim(item.Text, [item.Id])).ToArray();
        var summary = facts.FirstOrDefault() ?? new(packet.Citations[0].Text, [packet.Citations[0].Id]);
        var recommendations = packet.Citations.Where(item => item.Kind is "Knowledge" or "RelatedIncident")
            .Select(item => new AnalysisClaim(item.Kind == "Knowledge" ? "Review the cited approved runbook for applicability."
                : "Compare the cited resolved incident with the current symptoms.", [item.Id])).Take(6).ToArray();
        var supported = facts.FirstOrDefault(item => !item.Text.Contains("contained 0 distinct", StringComparison.Ordinal));
        var contrary = packet.Citations.FirstOrDefault(item => item.Kind == "Statistics" &&
            item.Text.Contains("contained 0 distinct", StringComparison.Ordinal));
        var report = new AnalysisReport(packet.IncidentId, facts.Length > 0 ? "analysis" : "insufficient_evidence",
            summary, facts, supported is not null ? [new("The affected request path or a dependency may explain the observed failure.",
                "low", supported.Citations, contrary is null ? [] : [contrary.Id],
                "Compare failed and successful requests and verify dependency state.")] : [],
            recommendations, [], ["Independent confirmation of the underlying cause and impact."]);
        return Task.FromResult(new InvestigationReply(new(AnalysisOutput.Serialize(report))));
    }
}
