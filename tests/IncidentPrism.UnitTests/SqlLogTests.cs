using IncidentPrism.Application.Incidents;
using IncidentPrism.Application.Telemetry;
using IncidentPrism.Infrastructure.Telemetry;
using Xunit;

namespace IncidentPrism.UnitTests;

public sealed class SqlLogTests
{
    [Theory]
    [InlineData(" Info ", SqlLogLevel.Information)]
    [InlineData("Error", SqlLogLevel.Error)]
    [InlineData("Warning", SqlLogLevel.Unknown)]
    [InlineData(null, SqlLogLevel.Unknown)]
    public void NormalizesOnlyConfirmedLevels(string? level, SqlLogLevel expected) =>
        Assert.Equal(expected, SqlLogIdentity.Normalize(level));

    [Fact]
    public void TimestampRequiresExplicitZoneAndRejectsAmbiguousAndInvalidOffsets()
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");
        Assert.Null(SqlLogIdentity.ToUtc(new DateTime(2026, 3, 29, 2, 15, 0), zone));
        Assert.Null(SqlLogIdentity.ToUtc(new DateTime(2026, 10, 25, 2, 15, 0), zone));
        var local = new DateTime(2026, 7, 1, 11, 3, 26, 363);
        Assert.Null(SqlLogIdentity.ToUtc(local, null));
        Assert.Equal(new DateTimeOffset(2026, 7, 1, 9, 3, 26, 363, TimeSpan.Zero), SqlLogIdentity.ToUtc(local, zone));
        Assert.Throws<TelemetryValidationException>(() => new SqlLogConfiguration(Threshold: 0).Validate());
        Assert.Throws<TelemetryValidationException>(() => new SqlLogConfiguration(TimeZone: "invalid").Validate());
    }

    [Fact]
    public void SourceIdentifierAndFingerprintAreScopedAndUseOnlyConfirmedErrors()
    {
        Assert.True(SqlLogIdentity.TryParse("sql-log-10-3", out var source, out var log));
        Assert.Equal(10L, source);
        Assert.Equal(3, log);
        Assert.False(SqlLogIdentity.TryParse("sql-log-010-3", out _, out _));
        Assert.False(SqlLogIdentity.TryParse("sql-log-10-2147483648", out _, out _));
        var observed = DateTimeOffset.UtcNow;
        var evidence = new TelemetryEvent(SqlLogIdentity.Id(10, 3), observed, null, 12, "test", "Error", "Error", null, null, null,
            new Dictionary<string, string> { ["opspilot.failure"] = "application-log-error", ["opspilot.operation"] = "sql-server-logs" });
        var occurrence = IncidentRules.Classify(1, RuleCode.ApplicationLogError, evidence)!;
        Assert.NotNull(occurrence);
        Assert.NotEqual(occurrence.Key, IncidentRules.Classify(1, RuleCode.ApplicationLogError, evidence with { Id = "sql-log-10-4" })!.Key);
        Assert.NotEqual(occurrence.Fingerprint, IncidentRules.Classify(2, RuleCode.ApplicationLogError, evidence)!.Fingerprint);
        Assert.Null(IncidentRules.Classify(1, RuleCode.SqlTimeout, evidence));
        Assert.Null(IncidentRules.Classify(1, RuleCode.ApplicationLogError, evidence with { Severity = "Information" }));
        Assert.Null(IncidentRules.Classify(1, RuleCode.ApplicationLogError, evidence with { Id = "event-1" }));
        Assert.Empty(IncidentRules.FirstWindow([occurrence, occurrence, occurrence], new()));
    }

    [Fact]
    public async Task ReaderRejectsUnapprovedConnectionAndInvalidCursorBeforeOpeningSql()
    {
        var token = TestContext.Current.CancellationToken;
        var reader = new SqlApplicationLogReader("Server=localhost;Database=OpsPilot_Dev;Integrated Security=true");
        var failure = await Assert.ThrowsAsync<SqlLogUnavailableException>(() => reader.HighWaterAsync(token));
        Assert.Equal("Source connection outside allowlist", failure.Category);
        await Assert.ThrowsAsync<TelemetryValidationException>(() => reader.SearchAsync(new(Cursor: "0.3.-2"), token));
        await Assert.ThrowsAsync<TelemetryValidationException>(() => reader.SearchAsync(new(From: DateTime.UtcNow), token));
    }
}
