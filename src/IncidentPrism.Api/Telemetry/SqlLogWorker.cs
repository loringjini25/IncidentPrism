using IncidentPrism.Application.Telemetry;
using IncidentPrism.Infrastructure.Telemetry;

namespace IncidentPrism.Api.Telemetry;

internal sealed class SqlLogWorker(IServiceScopeFactory scopes, ISqlLogProfiles profiles, IConfiguration configuration,
    CollectorRelay relay, ILogger<SqlLogWorker> logger) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        string.IsNullOrWhiteSpace(configuration.GetConnectionString("OpsPilot")) ? Task.CompletedTask :
            Task.WhenAll(Enumerable.Range(0, 4).Select(_ => PollAsync(stoppingToken)));

    private async Task PollAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
        try
        {
            do { await TickAsync(stoppingToken); }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }

    private async Task TickAsync(CancellationToken stoppingToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<ISqlLogStore>();
        SqlLogLease? lease = null;
        string? error = null;
        try
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
            deadline.CancelAfter(TimeSpan.FromSeconds(45));
            var token = deadline.Token;
            lease = await store.AcquireAsync(Guid.NewGuid().ToString("N"), token);
            if (lease is null) return;
            var reader = await profiles.OpenAsync(lease.Mapping, token);
            var high = await reader.HighWaterAsync(token);
            if (lease.Checkpoint is { } last && high < last)
            {
                if (last != lease.InitialLogId || last != lease.Baseline)
                    throw new SqlLogUnavailableException("Source identifier moved backwards");
                high = last;
            }
            IReadOnlyList<SqlLogRow> records = [];
            if (lease.Checkpoint is { } checkpoint && lease.Settings.TimeZone is not null)
            {
                var low = Math.Max(lease.Baseline!.Value, checkpoint - lease.Settings.Overlap);
                var overlap = checkpoint > low ? await reader.BatchAsync(low, checkpoint, lease.Settings.Overlap, token) : [];
                var forward = await reader.BatchAsync(checkpoint, high, lease.Settings.BatchSize, token);
                records = [.. overlap, .. forward];
                high = forward.Count == 0 ? checkpoint : forward[^1].LogId;
            }
            if (!await store.CommitAsync(lease, high, records, token)) return;
            if (await store.PendingAsync(lease, token) is { Count: > 0 } pending)
            {
                var payload = OtlpSanitizer.SqlLogs(pending);
                if (await relay.SendAsync("logs", payload, token))
                    await store.MarkAcceptedAsync(lease, pending.Select(item => item.Row.LogId).ToArray(), token);
                else error = "Collector delivery pending";
            }
        }
        catch (Exception failure) when (!stoppingToken.IsCancellationRequested)
        {
            error = failure switch
            {
                SqlLogUnavailableException unavailable => unavailable.Category,
                TelemetryValidationException => "Source schema or approval changed",
                OperationCanceledException => "Polling deadline exceeded",
                _ => "IncidentPrism persistence unavailable"
            };
            logger.LogWarning("SQL log poll failed for source {SourceId} ({Category})", lease?.Id, error);
        }
        finally
        {
            if (lease is not null)
            {
                using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                try { await store.ReleaseAsync(lease, error, cleanup.Token); }
                catch (Exception)
                {
                    logger.LogWarning("SQL log lease for source {SourceId} will expire after cleanup failed", lease.Id);
                }
            }
        }
    }
}
