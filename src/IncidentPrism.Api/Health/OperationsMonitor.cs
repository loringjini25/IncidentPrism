using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using IncidentPrism.Api.Incidents;
using IncidentPrism.Api.Telemetry;
using IncidentPrism.Application.Analysis;
using IncidentPrism.Application.Incidents;
using IncidentPrism.Infrastructure.Persistence;
using IncidentPrism.Infrastructure.Telemetry;

namespace IncidentPrism.Api.Health;

public sealed class OperationsSettings
{
    public bool Enabled { get; init; }
    public string? CollectorHealth { get; init; }
    public string? CollectorMetrics { get; init; }
    public int IntervalSeconds { get; init; } = 30;
    public int StaleSeconds { get; init; } = 180;
}

public sealed record OperationalAlert(string Id, string Severity, string State, DateTimeOffset At);
public sealed record OperationsSnapshot(DateTimeOffset? CheckedUtc, string Sql, string Seq, string Collector,
    string Detection, string Analysis, string Retention, int? StaleCheckpoints, int? Pending,
    int? FailedRecently, long IngestAccepted, long IngestUnavailable, long? ExportFailures, long? QueueSize,
    long? QueueCapacity, IReadOnlyList<OperationalAlert> Alerts)
{
    public bool Ready => Sql == "Healthy" && Seq == "Healthy" && Collector == "Healthy";
}

public sealed class OperationsState
{
    private OperationsSnapshot snapshot = new(null, "Unknown", "Unknown", "Unknown", "Unknown", "Unknown", "Unknown",
        null, null, null, 0, 0, null, null, null, []);
    private long accepted;
    private long unavailable;
    public OperationsSnapshot Snapshot => Volatile.Read(ref snapshot);
    public void Publish(OperationsSnapshot value) => Volatile.Write(ref snapshot, value);
    public void Accepted() => Interlocked.Increment(ref accepted);
    public void Unavailable() => Interlocked.Increment(ref unavailable);
    public (long Accepted, long Unavailable) Ingestion => (Interlocked.Read(ref accepted), Interlocked.Read(ref unavailable));
}

internal sealed class OperationsMonitor(IServiceScopeFactory scopes, IHttpClientFactory clients,
    IOptions<OperationsSettings> options, IOptions<SeqSettings> seq, IOptions<CollectorSettings> collector,
    IOptions<DetectionSettings> detection, DetectionMonitor detector, IAnalysisProvider analysis, AnalysisSettings ai,
    OperationsState state, TimeProvider clock, ILogger<OperationsMonitor> logger) : BackgroundService
{
    private readonly Dictionary<string, int> failures = [];
    private readonly HashSet<string> active = [];
    private readonly Queue<OperationalAlert> alerts = new();
    private long lastIngest;
    private long? lastExport;

    protected override async Task ExecuteAsync(CancellationToken shutdown)
    {
        var config = options.Value;
        if (!config.Enabled) return;
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(Math.Clamp(config.IntervalSeconds, 5, 120)), clock);
        try
        {
            do
            {
                var now = clock.GetUtcNow();
                using var client = clients.CreateClient("operations");
                var sql = SqlAsync(now, Math.Clamp(config.StaleSeconds, 60, 3600), shutdown);
                var seqState = ProbeAsync(client, seq.Value.Url is { } url ? url.TrimEnd('/') +
                    "/api/events?count=1&render=false" : null, seq.Value.ReadKey, shutdown);
                var collectorState = collector.Value.Url is null ? Task.FromResult("Disabled") :
                    ProbeAsync(client, config.CollectorHealth, null, shutdown);
                var metrics = MetricsAsync(client, config.CollectorMetrics, shutdown);
                await Task.WhenAll(sql, seqState, collectorState, metrics);

                var workload = await sql;
                var snapshot = detector.Snapshot;
                var detectionState = !detection.Value.Enabled ? "Disabled" :
                    snapshot.State == "Running" && (workload.Stale > 0 ||
                        snapshot.LastSuccessUtc < now.AddSeconds(-Math.Clamp(config.StaleSeconds, 60, 3600))) ? "Degraded" : snapshot.State;
                var aiState = !ai.Enabled ? "Disabled" : !analysis.Available ? "Unavailable" :
                    workload.OldQueue ? "Degraded" : workload.State == "Healthy" ? "Healthy" : "Unknown";
                var counts = state.Ingestion;
                var collectorMetrics = await metrics;
                Observe("sql.unavailable", "critical", workload.State == "Unavailable", now);
                Observe("seq.unavailable", "critical", await seqState == "Unavailable", now);
                Observe("collector.unavailable", "critical", await collectorState == "Unavailable", now);
                Observe("detection.stalled", "warning", detectionState is "Unavailable" or "Stopped" or "Degraded" or "Invalid configuration", now);
                Observe("analysis.stalled", "warning", aiState is "Degraded" or "Unavailable", now);
                Observe("retention.failed", "warning", workload.Retention == "Failed", now);
                Observe("ingest.unavailable", "warning", counts.Unavailable > lastIngest, now, 1);
                Observe("collector.export_failed", "warning", collectorMetrics.Failures > lastExport, now, 1);
                Observe("collector.queue_pressure", "warning", collectorMetrics.Size is { } size &&
                    collectorMetrics.Capacity is > 0 && size >= collectorMetrics.Capacity * 0.8, now);
                lastIngest = counts.Unavailable;
                lastExport = collectorMetrics.Failures;
                state.Publish(new(now, workload.State, await seqState, await collectorState, detectionState, aiState,
                    workload.Retention, workload.Stale, workload.Pending, workload.Failed, counts.Accepted, counts.Unavailable,
                    collectorMetrics.Failures, collectorMetrics.Size, collectorMetrics.Capacity, alerts.ToArray()));
            } while (await timer.WaitForNextTickAsync(shutdown));
        }
        catch (OperationCanceledException) when (shutdown.IsCancellationRequested) { }
    }

    private void Observe(string id, string severity, bool failed, DateTimeOffset now, int threshold = 2)
    {
        var count = failed ? Math.Min(threshold, failures.GetValueOrDefault(id) + 1) : 0;
        failures[id] = count;
        var transition = count >= threshold ? active.Add(id) ? "Raised" : null :
            !failed && active.Remove(id) ? "Recovered" : null;
        if (transition is null) return;
        if (alerts.Count == 40) alerts.Dequeue();
        alerts.Enqueue(new(id, severity, transition, now));
        logger.LogWarning("Operational alert {AlertId} {Severity} {Transition}", id, severity, transition);
    }

    private async Task<(string State, int? Stale, int? Pending, int? Failed, bool OldQueue, string Retention)> SqlAsync(
        DateTimeOffset now, int staleSeconds, CancellationToken stop)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<OpsPilotDbContext>();
        if (string.IsNullOrWhiteSpace(db.Database.GetConnectionString())) return ("Disabled", null, null, null, false, "Unknown");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stop);
        deadline.CancelAfter(TimeSpan.FromSeconds(4));
        try
        {
            var staleAt = now.UtcDateTime.AddSeconds(-staleSeconds);
            var since = now.AddHours(-1);
            var overdue = now.AddMinutes(-3);
            var row = await db.Database.SqlQuery<WorkloadStatus>($"""
                SELECT (SELECT COUNT(*) FROM dbo.DetectionProgress p
                        JOIN dbo.ApplicationEnvironments ae ON ae.ApplicationEnvironmentId=p.ScopeId
                        JOIN dbo.Applications a ON a.ApplicationId=ae.ApplicationId
                        LEFT JOIN dbo.DetectionRuleOverrides r ON r.[Rule]=p.[Rule]
                        WHERE a.ArchivedUtc IS NULL AND
                        ((r.Enabled=1) OR (r.Enabled IS NULL AND
                          ((p.[Rule]=1 AND {detection.Value.Http500.Enabled}=1) OR
                           (p.[Rule]=2 AND {detection.Value.SqlTimeout.Enabled}=1) OR
                           (p.[Rule]=3 AND {detection.Value.DatabaseConnection.Enabled}=1))))
                        AND EXISTS (SELECT 1 FROM dbo.ServiceRegistrations s WHERE s.ApplicationEnvironmentId=p.ScopeId AND s.Enabled=1)
                        AND p.WatermarkUtc < {staleAt}) AS Stale,
                       (SELECT COUNT(*) FROM dbo.AiInvestigationRuns WHERE Status=0) AS Pending,
                       (SELECT COUNT(*) FROM dbo.AiInvestigationRuns WHERE Status=3 AND FinishedUtc >= {since}) AS Failed,
                       CONVERT(bit, CASE WHEN EXISTS (SELECT 1 FROM dbo.AiInvestigationRuns
                         WHERE (Status=0 AND RequestedUtc < {overdue}) OR (Status=1 AND LeaseUntilUtc < {now})) THEN 1 ELSE 0 END) AS OldQueue,
                       (SELECT TOP 1 [Action] FROM dbo.AuditRecords WHERE ResourceType='Retention' ORDER BY AuditId DESC) AS Retention
                """).SingleAsync(deadline.Token);
            return ("Healthy", row.Stale, row.Pending, row.Failed, row.OldQueue, row.Retention switch
            {
                "RetentionCompleted" => "Completed", "RetentionFailed" => "Failed", _ => "Unknown"
            });
        }
        catch (Exception error) when (!stop.IsCancellationRequested &&
            error is Microsoft.Data.SqlClient.SqlException or OperationCanceledException or InvalidOperationException)
        {
            return ("Unavailable", null, null, null, false, "Unknown");
        }
    }

    private sealed class WorkloadStatus
    {
        public int Stale { get; set; }
        public int Pending { get; set; }
        public int Failed { get; set; }
        public bool OldQueue { get; set; }
        public string? Retention { get; set; }
    }

    private static async Task<string> ProbeAsync(HttpClient client, string? url, string? key, CancellationToken token)
    {
        if (url is null) return "Disabled";
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            if (key is not null) request.Headers.TryAddWithoutValidation("X-Seq-ApiKey", key);
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
            return response.IsSuccessStatusCode ? "Healthy" : "Unavailable";
        }
        catch (Exception error) when (!token.IsCancellationRequested && error is HttpRequestException or OperationCanceledException)
        { return "Unavailable"; }
    }

    private static async Task<(long? Failures, long? Size, long? Capacity)> MetricsAsync(HttpClient client, string? url,
        CancellationToken token)
    {
        if (url is null) return default;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(3));
        try
        {
            using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, limit.Token);
            if (!response.IsSuccessStatusCode) return default;
            await using var stream = await response.Content.ReadAsStreamAsync(limit.Token);
            var bytes = new byte[65536];
            var read = await stream.ReadAtLeastAsync(bytes, bytes.Length, false, limit.Token);
            if (read == bytes.Length) return default;
            var metrics = Encoding.UTF8.GetString(bytes, 0, read).Split('\n');
            return (Sum("otelcol_exporter_send_failed_log_records", "otelcol_exporter_send_failed_spans"),
                Sum("otelcol_exporter_queue_size"), Sum("otelcol_exporter_queue_capacity"));

            long? Sum(params string[] names)
            {
                long? sum = null;
                foreach (var line in metrics)
                {
                    var space = line.LastIndexOf(' ');
                    if (space <= 0 || !names.Any(name => line.StartsWith(name + "{", StringComparison.Ordinal) ||
                        line.StartsWith(name + " ", StringComparison.Ordinal) || line.StartsWith(name + "_total", StringComparison.Ordinal)) ||
                        !double.TryParse(line.AsSpan(space + 1), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ||
                        !double.IsFinite(value) || value is < 0 or > 1e15) continue;
                    sum = (sum ?? 0) + (long)value;
                }
                return sum;
            }
        }
        catch (Exception error) when (!token.IsCancellationRequested && error is HttpRequestException or OperationCanceledException or IOException)
        { return default; }
    }

    public static bool ValidProbe(string? endpoint, string privateHost) => endpoint is null || SeqSettings.ValidEndpoint(endpoint, privateHost);
}
