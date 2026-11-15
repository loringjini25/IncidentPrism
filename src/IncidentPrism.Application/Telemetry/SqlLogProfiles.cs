namespace IncidentPrism.Application.Telemetry;

public sealed record SqlLogTarget(string Profile, string Database, string Schema, string Table);
public sealed record SqlLogTable(string Schema, string Name);
public sealed record SqlLogColumn(string Name, string Type, bool Nullable, bool IncreasingIdentity, bool Unique);
public sealed record SqlLogProfile(string Id, string Name, string Endpoint, IReadOnlyList<string> Databases);
public sealed record SqlLogMapping(SqlLogTarget Target, string Identifier, string Timestamp, string Severity,
    string? Event = null, string? Classification = null, string? Message = null,
    IReadOnlyDictionary<string, SqlLogLevel>? Levels = null, IReadOnlyDictionary<string, string>? ApprovedEvents = null,
    string? Endpoint = null);
public sealed record SqlLogPreview(SqlLogMapping Mapping, SqlLogPage Page, int LatestId);

public interface ISqlLogProfiles
{
    IReadOnlyList<SqlLogProfile> Profiles();
    Task TestAsync(string profile, string database, CancellationToken token);
    Task<IReadOnlyList<string>> DatabasesAsync(string profile, CancellationToken token);
    Task<IReadOnlyList<SqlLogTable>> TablesAsync(string profile, string database, string? search, CancellationToken token);
    Task<IReadOnlyList<SqlLogColumn>> ColumnsAsync(SqlLogTarget target, CancellationToken token);
    Task<SqlLogPreview> PreviewAsync(SqlLogMapping mapping, CancellationToken token);
    Task<ISqlLogReader> OpenAsync(SqlLogMapping? mapping, CancellationToken token);
}
