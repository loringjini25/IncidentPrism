using IncidentPrism.Application.Analysis;
using IncidentPrism.Application.Registry;

namespace IncidentPrism.Api.Analysis;

internal sealed class AnalysisWorker(IServiceScopeFactory scopes, IAnalysisProvider provider, AnalysisSettings options,
    TimeProvider clock, ILogger<AnalysisWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!provider.Available) return;
        try
        {
            await Task.WhenAll(Enumerable.Range(0, options.MaxConcurrent).Select(_ => ProcessAsync(stoppingToken)));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }

    private async Task ProcessAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2), clock);
        do
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var store = scope.ServiceProvider.GetRequiredService<IAnalysisStore>();
                using var claimDeadline = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                claimDeadline.CancelAfter(TimeSpan.FromSeconds(10));
                if (await store.ClaimAsync(options, claimDeadline.Token) is { } lease)
                    await ExecuteRunAsync(store, scope.ServiceProvider.GetRequiredService<AnalysisEvidence>(),
                        scope.ServiceProvider.GetRequiredService<InvestigationWorkflow>(), lease, stoppingToken);
            }
            catch (Exception error) when (!stoppingToken.IsCancellationRequested)
            {
                var cause = error.GetBaseException();
                logger.LogWarning("AI analysis queue processing failed ({FailureType}, SQL code {SqlCode}). Any active lease will expire.",
                    cause.GetType().Name, (cause as Microsoft.Data.SqlClient.SqlException)?.Number);
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private async Task ExecuteRunAsync(IAnalysisStore store, AnalysisEvidence evidence, InvestigationWorkflow workflow,
        AnalysisLease lease, CancellationToken stoppingToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(lease.Investigation ? options.InvestigationSeconds : 100));
        AnalysisCompletion completion;
        var providerStarted = false;
        long started = 0;
        ProviderReply? reply = null;
        try
        {
            if (lease.Provider != options.Provider || lease.Model != options.EffectiveModel ||
                lease.PromptVersion != (lease.Investigation ? InvestigationTools.PromptVersion : AnalysisOutput.PromptVersion) ||
                lease.SchemaVersion != AnalysisOutput.SchemaVersion)
            {
                completion = new("configuration_changed");
            }
            else
            {
                using var evidenceDeadline = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);
                evidenceDeadline.CancelAfter(TimeSpan.FromSeconds(25));
                var packet = await evidence.CollectAsync(lease, options.InputTokens, evidenceDeadline.Token);
                var reservation = await store.ReserveAsync(lease, options, deadline.Token);
                if (reservation is not null)
                {
                    completion = new(reservation);
                }
                else if (lease.Investigation)
                {
                    providerStarted = true;
                    started = clock.GetTimestamp();
                    completion = await workflow.ExecuteAsync(lease, packet, deadline.Token);
                }
                else
                {
                    using var providerDeadline = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);
                    providerDeadline.CancelAfter(TimeSpan.FromSeconds(options.TimeoutSeconds));
                    started = clock.GetTimestamp();
                    providerStarted = true;
                    reply = await provider.AnalyzeAsync(packet, providerDeadline.Token);
                    var result = reply.Failure is null ? AnalysisOutput.Validate(reply.Json, packet) : null;
                    completion = new(reply.Failure ?? (result is null ? "invalid_output" : null), result, reply, Elapsed());
                }
            }
        }
        catch (RegistryException) { completion = new("access_revoked"); }
        catch (OperationCanceledException) when (!stoppingToken.IsCancellationRequested)
        {
            completion = new(providerStarted ? "provider_outcome_unknown" : "evidence_timeout", Reply: reply,
                ProviderMs: providerStarted ? Elapsed() : null);
        }
        catch (Exception) when (!stoppingToken.IsCancellationRequested)
        {
            completion = new(providerStarted ? "provider_outcome_unknown" : "evidence_unavailable", Reply: reply,
                ProviderMs: providerStarted ? Elapsed() : null);
        }

        using var finish = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        finish.CancelAfter(TimeSpan.FromSeconds(10));
        await store.FinishAsync(lease, completion, options, finish.Token);
        if (completion.Failure is not null) logger.LogInformation("AI run {RunId} ended with {Category}", lease.Id, completion.Failure);

        long Elapsed() => (long)clock.GetElapsedTime(started).TotalMilliseconds;
    }
}
