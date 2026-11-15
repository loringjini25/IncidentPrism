using IncidentPrism.Application.Telemetry;

namespace IncidentPrism.Application.Incidents;

public sealed record DetectionCheckpoint(RuleCode Rule, int Version, DateTimeOffset WatermarkUtc, DateTimeOffset? LastWindowStartUtc,
    DateTimeOffset? LastSuccessUtc);
public sealed record DetectionLease(long ScopeId, RuleCode Rule, string Owner, long Fence, int Version, DateTimeOffset Watermark);
public sealed record DetectionCounts(int Processed, int Deduplicated, int Created);

public interface IDetectionStore
{
    Task<IReadOnlyList<long>> ScopesAsync(long after, CancellationToken token);
    Task<bool?> RuleOverrideAsync(RuleCode rule, CancellationToken token);
    Task SetRuleOverrideAsync(RuleCode rule, bool enabled, long actorId, CancellationToken token);
    Task<DetectionLease?> AcquireAsync(long scope, RuleCode code, int version, string owner,
        TimeSpan leaseDuration, TimeSpan initialLookback, CancellationToken token);
    Task<DetectionCounts?> CommitAsync(DetectionLease lease, RuleSettings rule, DateTimeOffset from,
        DateTimeOffset to, IReadOnlyList<FailureOccurrence> occurrences, CancellationToken token);
    Task ReleaseAsync(DetectionLease lease, CancellationToken token);
}

public sealed class IncompleteDetectionSliceException : Exception;

public sealed class DetectionEvaluator(ITelemetryStore telemetry)
{
    public async Task<IReadOnlyList<FailureOccurrence>> ReadAsync(DetectionLease lease, DateTimeOffset from,
        DateTimeOffset to, int maxPages, CancellationToken token)
    {
        var occurrences = new List<FailureOccurrence>();
        var cursors = new HashSet<string>(StringComparer.Ordinal);
        string? cursor = null;
        for (var page = 0; page < maxPages; page++)
        {
            token.ThrowIfCancellationRequested();
            var result = await telemetry.SearchAsync(lease.ScopeId, TelemetrySignal.Detection,
                new(From: from, To: to, Limit: 100, Cursor: cursor, Failure: lease.Rule switch
                {
                    RuleCode.Http500 => "http-500", RuleCode.SqlTimeout => "sql-timeout",
                    RuleCode.DatabaseConnection => "database-connection",
                    _ => throw new ArgumentOutOfRangeException(nameof(lease))
                }), null, token);
            foreach (var item in result.Items)
            {
                if (item.Timestamp >= from && item.Timestamp < to &&
                    IncidentRules.Classify(lease.ScopeId, lease.Rule, item) is { } occurrence)
                    occurrences.Add(occurrence);
            }

            cursor = result.NextCursor;
            if (cursor is null) return occurrences;
            if (!cursors.Add(cursor)) break;
        }
        throw new IncompleteDetectionSliceException();
    }
}
