using IncidentPrism.Application.Incidents;
using IncidentPrism.Application.Telemetry;
using Xunit;

namespace IncidentPrism.UnitTests;

public sealed class IncidentRuleTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-11-13T12:00:00Z");

    [Theory]
    [InlineData(RuleCode.Http500, "http-500")]
    [InlineData(RuleCode.SqlTimeout, "sql-timeout")]
    [InlineData(RuleCode.DatabaseConnection, "database-connection")]
    public void ClassifiesOnlyCanonicalLogs(RuleCode rule, string code)
    {
        var item = Event(1, code);
        var occurrence = Assert.IsType<FailureOccurrence>(IncidentRules.Classify(5, rule, item));
        Assert.Equal(code, occurrence.Category);
        Assert.Null(IncidentRules.Classify(5, rule, item with { Start = Now }));
        Assert.NotEqual(occurrence.Fingerprint, IncidentRules.Classify(6, rule, item)?.Fingerprint);
        Assert.NotEqual(occurrence.Fingerprint, IncidentRules.Classify(5, rule, item with { ServiceId = 2 })?.Fingerprint);
        Assert.Equal(occurrence.Key, IncidentRules.Classify(5, rule, item with { Id = "event-replayed" })?.Key);
    }

    [Fact]
    public void SlidingWindowIncludesBoundaryAndExcludesDuplicates()
    {
        var first = IncidentRules.Classify(5, RuleCode.Http500, Event(1, "http-500"))!;
        var second = IncidentRules.Classify(5, RuleCode.Http500, Event(2, "http-500"))!;
        var rules = new RuleSettings(Threshold: 2, WindowSeconds: 300);
        Assert.Empty(IncidentRules.FirstWindow([first, first], rules));
        Assert.Equal(2, IncidentRules.FirstWindow([first, second with
        { Evidence = second.Evidence with { Timestamp = Now.AddSeconds(300) } }], rules).Count);
        Assert.Empty(IncidentRules.FirstWindow([first, second with
        { Evidence = second.Evidence with { Timestamp = Now.AddSeconds(301) } }], rules));
    }

    [Theory]
    [InlineData(IncidentStatus.Open, IncidentStatus.Acknowledged, true)]
    [InlineData(IncidentStatus.Open, IncidentStatus.Investigating, false)]
    [InlineData(IncidentStatus.Open, IncidentStatus.Resolved, true)]
    [InlineData(IncidentStatus.Acknowledged, IncidentStatus.Investigating, true)]
    [InlineData(IncidentStatus.Investigating, IncidentStatus.Resolved, true)]
    [InlineData(IncidentStatus.Resolved, IncidentStatus.Open, true)]
    [InlineData(IncidentStatus.Resolved, IncidentStatus.Acknowledged, false)]
    public void LifecycleIsExplicit(IncidentStatus from, IncidentStatus to, bool expected) =>
        Assert.Equal(expected, IncidentLifecycle.CanTransition(from, to));

    [Fact]
    public void InvalidSettingsAreRejected()
    {
        Assert.True(new DetectionSettings().IsValid());
        Assert.False(new DetectionSettings { PollSeconds = 0 }.IsValid());
        Assert.False(new DetectionSettings { Http500 = new(Threshold: 101) }.IsValid());
        Assert.False(new DetectionSettings { SqlTimeout = new(Severity: (IncidentSeverity)99) }.IsValid());
    }

    [Fact]
    public async Task PagedEvaluationRejectsIncompleteSlicesAndHonorsCancellation()
    {
        var store = new Pages();
        var evaluator = new DetectionEvaluator(store);
        var lease = new DetectionLease(5, RuleCode.Http500, "owner", 1, 1, Now);
        var token = TestContext.Current.CancellationToken;
        await Assert.ThrowsAsync<IncompleteDetectionSliceException>(() =>
            evaluator.ReadAsync(lease, Now.AddSeconds(-1), Now.AddSeconds(1), 1, token));
        Assert.Equal(2, (await evaluator.ReadAsync(lease, Now.AddSeconds(-1), Now.AddSeconds(1), 2, token)).Count);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            evaluator.ReadAsync(lease, Now.AddSeconds(-1), Now.AddSeconds(1), 2, cancellation.Token));
    }

    private static TelemetryEvent Event(int index, string code) => new(
        $"event-{index:x}", Now, null, 1, "sample", "Error", "Application exception",
        index.ToString("x32"), index.ToString("x16"), null,
        new Dictionary<string, string> { ["opspilot.failure"] = code, ["opspilot.operation"] = "work",
            ["http.response.status_code"] = "500" });

    private sealed class Pages : ITelemetryStore
    {
        public Task<TelemetryPage> SearchAsync(long scopeId, TelemetrySignal signal, TelemetryQuery query, string? eventId, CancellationToken token) =>
            Task.FromResult(query.Cursor is null ? new TelemetryPage([Event(1, "http-500")], "event-1")
                : new TelemetryPage([Event(2, "http-500")], null));
    }
}
