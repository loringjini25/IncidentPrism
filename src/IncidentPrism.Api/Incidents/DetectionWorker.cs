using Microsoft.Extensions.Options;
using IncidentPrism.Application.Incidents;
using IncidentPrism.Application.Telemetry;
using IncidentPrism.Infrastructure.Telemetry;

namespace IncidentPrism.Api.Incidents;

public sealed record DetectionHealth(string State, DateTimeOffset? LastSuccessUtc = null, string? LastError = null,
    int LeaseContention = 0, int Processed = 0, int Deduplicated = 0, int Created = 0, double DurationMs = 0);

public sealed class DetectionMonitor
{
    private DetectionHealth snapshot = new("Disabled");
    public DetectionHealth Snapshot => Volatile.Read(ref snapshot);
    public void Report(DetectionHealth health) => Volatile.Write(ref snapshot, health);
}

internal sealed class DetectionWorker(IServiceScopeFactory scopes, IOptions<DetectionSettings> options,
    IOptions<SeqSettings> seq, IConfiguration configuration, DetectionMonitor monitor, TimeProvider clock,
    ILogger<DetectionWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var config = options.Value;
        if (!config.Enabled || !config.IsValid())
        {
            monitor.Report(new(config.Enabled ? "Invalid configuration" : "Disabled"));
            return;
        }
        if (string.IsNullOrWhiteSpace(configuration.GetConnectionString("OpsPilot")) ||
            string.IsNullOrWhiteSpace(seq.Value.Url) || string.IsNullOrWhiteSpace(seq.Value.ReadKey))
        {
            monitor.Report(new("Unavailable", LastError: "SQL Server or Seq is unconfigured"));
            return;
        }
        monitor.Report(new("Starting"));
        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(config.PollSeconds), clock);
            long scopeCursor = 0;
            do
            {
                var start = clock.GetTimestamp();
                try
                {
                    var result = await PollAsync(config, scopeCursor, stoppingToken);
                    scopeCursor = result.Cursor;
                    monitor.Report(new(result.Error is null ? "Running" : "Unavailable",
                        result.Error is null ? clock.GetUtcNow() : monitor.Snapshot.LastSuccessUtc,
                        result.Error, result.Contention, result.Processed, result.Deduplicated, result.Created,
                        clock.GetElapsedTime(start).TotalMilliseconds));
                }
                catch (Exception error) when (!stoppingToken.IsCancellationRequested)
                {
                    monitor.Report(new("Unavailable", monitor.Snapshot.LastSuccessUtc, FailureName(error)));
                    logger.LogWarning("Incident detection poll failed ({Failure})", FailureName(error));
                }
            } while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
        finally { monitor.Report(monitor.Snapshot with { State = "Stopped" }); }
    }

    private async Task<(long Cursor, int Contention, int Processed, int Deduplicated, int Created, string? Error)> PollAsync(
        DetectionSettings config, long after, CancellationToken stoppingToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var catalog = scope.ServiceProvider.GetRequiredService<IDetectionStore>();
        var ids = await catalog.ScopesAsync(after, stoppingToken);
        var contention = 0;
        var processed = 0;
        var deduplicated = 0;
        var created = 0;
        string? failure = null;
        foreach (var id in ids)
        {
            foreach (var code in DetectionSettings.SeqRules)
            {
                stoppingToken.ThrowIfCancellationRequested();
                var rule = config.For(code);
                if (!(await catalog.RuleOverrideAsync(code, stoppingToken) ?? rule.Enabled)) continue;
                await using var batch = scopes.CreateAsyncScope();
                var store = batch.ServiceProvider.GetRequiredService<IDetectionStore>();
                var evaluator = batch.ServiceProvider.GetRequiredService<DetectionEvaluator>();
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                deadline.CancelAfter(TimeSpan.FromSeconds(45));
                var token = deadline.Token;
                DetectionLease? lease = null;
                try
                {
                    lease = await store.AcquireAsync(id, code, rule.Version, Guid.NewGuid().ToString("N"),
                        TimeSpan.FromSeconds(60), TimeSpan.FromSeconds(config.LatenessSeconds + config.SliceSeconds), token);
                    if (lease is null) { contention++; continue; }
                    var safeEnd = clock.GetUtcNow().AddSeconds(-config.LatenessSeconds);
                    if (safeEnd <= lease.Watermark) continue;
                    var until = lease.Watermark.AddSeconds(config.SliceSeconds);
                    if (until > safeEnd) until = safeEnd;
                    var from = lease.Watermark.AddSeconds(-config.ReplaySeconds - rule.WindowSeconds);
                    var records = await evaluator.ReadAsync(lease, from, until, config.MaxPages, token);
                    if (await store.CommitAsync(lease, rule, from, until, records, token) is { } counts)
                    {
                        processed += counts.Processed;
                        deduplicated += counts.Deduplicated;
                        created += counts.Created;
                        lease = null;
                    }
                    else contention++;
                }
                catch (Exception error) when (!stoppingToken.IsCancellationRequested)
                {
                    failure = FailureName(error);
                    logger.LogWarning("Detection slice failed for scope {Scope} and rule {Rule} ({Failure})", id, code, failure);
                }
                finally
                {
                    if (lease is not null && !stoppingToken.IsCancellationRequested)
                    {
                        using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                        try { await store.ReleaseAsync(lease, cleanup.Token); }
                        catch (Exception) { logger.LogWarning("Detection lease will expire after cleanup could not complete."); }
                    }
                }
            }
        }
        return (ids.Count < 32 ? 0 : ids[^1], contention, processed, deduplicated, created, failure);
    }

    private static string FailureName(Exception error) => error switch
    {
        TelemetryUnavailableException => "Seq unavailable",
        IncompleteDetectionSliceException => "Slice incomplete",
        OperationCanceledException => "Evaluation deadline exceeded",
        _ => "Persistence or configuration unavailable"
    };
}
