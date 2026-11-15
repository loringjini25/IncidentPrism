using IncidentPrism.Application.Access;

namespace IncidentPrism.Application.Telemetry;

public sealed record SqlLogLease(long Id, long Fence, SqlLogConfiguration Settings, int? Baseline, int? Checkpoint,
    SqlLogMapping? Mapping = null, int? InitialLogId = null);
public sealed record SqlLogExport(ProducerBinding Binding, long SourceId, SqlLogRow Row, DateTimeOffset Timestamp);

public interface ISqlLogStore
{
    Task<IReadOnlyList<SqlLogSourceView>> ListAsync(long scope, CancellationToken token);
    Task<IReadOnlyList<SqlLogSourceView>> ListForAdminAsync(long after, RegistryActor actor, CancellationToken token);
    Task<SqlLogSourceView?> FindAsync(long scope, long id, CancellationToken token);
    Task<SqlLogSourceView> RegisterAsync(long scope, SqlLogRegistration input, RegistryActor actor, CancellationToken token);
    Task<SqlLogSourceView> ConfigureAsync(long scope, long id, SqlLogConfiguration config, RegistryActor actor, CancellationToken token);
    Task<SqlLogBackfillResult> BackfillAsync(long scope, long id, IReadOnlyList<SqlLogRow> rows, bool import,
        RegistryActor actor, CancellationToken token);
    Task<SqlLogLease?> AcquireAsync(string owner, CancellationToken token);
    Task<bool> CommitAsync(SqlLogLease lease, int highWater, IReadOnlyList<SqlLogRow> rows, CancellationToken token);
    Task<IReadOnlyList<SqlLogExport>> PendingAsync(SqlLogLease lease, CancellationToken token);
    Task MarkAcceptedAsync(SqlLogLease lease, IReadOnlyList<int> ids, CancellationToken token);
    Task ReleaseAsync(SqlLogLease lease, string? error, CancellationToken token);
}
