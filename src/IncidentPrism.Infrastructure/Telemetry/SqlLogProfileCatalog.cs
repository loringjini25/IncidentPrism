using System.Data;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using IncidentPrism.Application.Telemetry;
using static IncidentPrism.Infrastructure.Telemetry.SqlApplicationLogReader;

namespace IncidentPrism.Infrastructure.Telemetry;

public sealed class SqlLogProfileCatalog(IConfiguration configuration, ISqlLogReader legacy) : ISqlLogProfiles
{
    private const int MaxDatabases = 16;

    public IReadOnlyList<SqlLogProfile> Profiles() => configuration.GetSection("SqlLogs:Profiles").GetChildren()
        .Where(value => !value.Key.Equals("legacy", StringComparison.OrdinalIgnoreCase))
        .Select(ReadProfile).OfType<SqlLogProfile>().OrderBy(item => item.Name, StringComparer.OrdinalIgnoreCase).Take(32)
        .Concat(LegacyProfile() is { } profile ? [profile] : []).ToArray();

    private SqlLogProfile? LegacyProfile()
    {
        var connection = configuration.GetConnectionString("SlNewLogs");
        if (string.IsNullOrWhiteSpace(connection)) return null;
        try
        {
            var settings = Harden(connection);
            return settings.DataSource is ("localhost" or "lpc:localhost" or "127.0.0.1") &&
                settings.InitialCatalog.Equals("SL_New", StringComparison.OrdinalIgnoreCase)
                ? new("legacy", "Local SL_New", settings.DataSource, ["SL_New"]) : null;
        }
        catch (SqlLogUnavailableException) { return null; }
    }

    private static SqlLogProfile? ReadProfile(IConfigurationSection section)
    {
        var endpoint = section["Endpoint"];
        var databases = section.GetSection("Databases").GetChildren().Select(item => item.Value).OfType<string>().Where(ApprovedDatabase)
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(MaxDatabases).ToArray();
        return section.Key.Length is > 0 and <= 64 && endpoint is { Length: > 0 and <= 255 } &&
            endpoint == endpoint.Trim() && databases.Length > 0
            ? new(section.Key, section["Name"] ?? section.Key, endpoint, databases) : null;
    }

    private static bool ApprovedDatabase(string database) => ValidIdentifier(database) &&
        !new[] { "master", "model", "msdb", "tempdb" }.Contains(database, StringComparer.OrdinalIgnoreCase);

    private SqlLogProfile RequireProfile(string id) =>
        Profiles().SingleOrDefault(profile => profile.Id.Equals(id, StringComparison.OrdinalIgnoreCase))
        ?? throw new TelemetryValidationException("Choose an approved SQL connection profile.");

    private (string Connection, SqlLogProfile Profile, string Database) Destination(string id, string database)
    {
        var profile = RequireProfile(id);
        var approved = profile.Databases.FirstOrDefault(value => value.Equals(database, StringComparison.OrdinalIgnoreCase))
            ?? throw new TelemetryValidationException("This database is outside the connection profile allowlist.");
        var section = configuration.GetSection("SqlLogs:Profiles").GetSection(profile.Id);
        var connectionName = section["ConnectionStringName"] ?? profile.Id;
        var connection = configuration.GetConnectionString(profile.Id == "legacy" ? "SlNewLogs" : connectionName);
        if (profile.Id != "legacy" && section["SecretFile"] is { Length: > 0 } path)
        {
            try
            {
                var file = new FileInfo(path);
                if (!file.Exists || file.Length is <= 0 or > 16384) throw new IOException();
                connection = File.ReadAllText(path).TrimEnd('\r', '\n');
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
            {
                throw new SqlLogUnavailableException("Source profile secret unavailable");
            }
        }
        if (string.IsNullOrWhiteSpace(connection)) throw new SqlLogUnavailableException("Source connection unconfigured");
        var settings = Harden(connection);
        if (!settings.DataSource.Equals(profile.Endpoint, StringComparison.OrdinalIgnoreCase))
            throw new SqlLogUnavailableException("Source connection outside allowlist");
        // Select only the approved catalog, including when the profile uses a different default catalog.
        settings.InitialCatalog = approved;
        return (settings.ConnectionString, profile, approved);
    }

    public async Task TestAsync(string profile, string database, CancellationToken token)
    {
        var target = Destination(profile, database);
        var actual = await QueryAsync(target.Connection, "SELECT DB_NAME()", null, async rows =>
        {
            await rows.ReadAsync(token);
            return rows.GetString(0);
        }, token);
        if (!actual.Equals(target.Database, StringComparison.OrdinalIgnoreCase))
            throw new SqlLogUnavailableException("Source connection outside allowlist");
    }

    public async Task<IReadOnlyList<string>> DatabasesAsync(string profile, CancellationToken token)
    {
        var approved = RequireProfile(profile).Databases;
        var readable = await Task.WhenAll(approved.Select(async database =>
        {
            try { await TestAsync(profile, database, token); return database; }
            catch (SqlLogUnavailableException) { return null; }
        }));
        return readable.OfType<string>().ToArray();
    }

    public Task<IReadOnlyList<SqlLogTable>> TablesAsync(string profile, string database, string? search, CancellationToken token)
    {
        if (search?.Length > 128) throw new TelemetryValidationException("Table search is too long.");
        var target = Destination(profile, database);
        return QueryAsync<IReadOnlyList<SqlLogTable>>(target.Connection, """
            SELECT TOP (200) s.name,t.name
            FROM sys.tables t JOIN sys.schemas s ON s.schema_id=t.schema_id
            WHERE t.is_ms_shipped=0 AND HAS_PERMS_BY_NAME(QUOTENAME(s.name)+'.'+QUOTENAME(t.name),'OBJECT','SELECT')=1
                AND (@search IS NULL OR CHARINDEX(@search,t.name)>0 OR CHARINDEX(@search,s.name)>0)
            ORDER BY s.name,t.name
            """, cmd => Parameter(cmd, "@search", SqlDbType.NVarChar, search, 128), async rows =>
        {
            var result = new List<SqlLogTable>();
            while (await rows.ReadAsync(token)) result.Add(new(rows.GetString(0), rows.GetString(1)));
            return result;
        }, token);
    }

    public Task<IReadOnlyList<SqlLogColumn>> ColumnsAsync(SqlLogTarget target, CancellationToken token) =>
        ReadColumnsAsync(Destination(target.Profile, target.Database).Connection, target, token);

    private static async Task<IReadOnlyList<SqlLogColumn>> ReadColumnsAsync(string connection, SqlLogTarget target, CancellationToken token)
    {
        if (!ValidIdentifier(target.Schema) || !ValidIdentifier(target.Table))
            throw new TelemetryValidationException("Choose a schema and table from discovery.");
        var columns = await QueryAsync(connection, """
            SELECT TOP (1024) c.name, TYPE_NAME(c.system_type_id), c.is_nullable,
                CAST(CASE WHEN ic.column_id IS NOT NULL AND TRY_CONVERT(bigint,ic.seed_value)>0
                   AND TRY_CONVERT(bigint,ic.increment_value)>0 THEN 1 ELSE 0 END AS bit),
                CAST(CASE WHEN EXISTS (
                    SELECT 1 FROM sys.indexes i JOIN sys.index_columns ix
                      ON ix.object_id=i.object_id AND ix.index_id=i.index_id
                    WHERE i.object_id=t.object_id AND i.is_unique=1 AND i.is_disabled=0 AND i.has_filter=0
                      AND i.is_hypothetical=0 AND ix.column_id=c.column_id AND ix.key_ordinal=1
                      AND NOT EXISTS (SELECT 1 FROM sys.index_columns more
                         WHERE more.object_id=i.object_id AND more.index_id=i.index_id AND more.key_ordinal>1)
                  ) THEN 1 ELSE 0 END AS bit)
            FROM sys.tables t JOIN sys.schemas s ON s.schema_id=t.schema_id
                JOIN sys.columns c ON c.object_id=t.object_id
                LEFT JOIN sys.identity_columns ic ON ic.object_id=c.object_id AND ic.column_id=c.column_id
            WHERE s.name COLLATE Latin1_General_100_BIN2=@schema AND t.name COLLATE Latin1_General_100_BIN2=@table
                AND DATALENGTH(s.name)=DATALENGTH(@schema) AND DATALENGTH(t.name)=DATALENGTH(@table)
                AND t.is_ms_shipped=0 AND HAS_PERMS_BY_NAME(QUOTENAME(s.name)+'.'+QUOTENAME(t.name),'OBJECT','SELECT')=1
            ORDER BY c.column_id
            """, cmd =>
        {
            Parameter(cmd, "@schema", SqlDbType.NVarChar, target.Schema, 128);
            Parameter(cmd, "@table", SqlDbType.NVarChar, target.Table, 128);
        }, async rows =>
        {
            var result = new List<SqlLogColumn>();
            while (await rows.ReadAsync(token))
                result.Add(new(rows.GetString(0), rows.IsDBNull(1) ? "unsupported" : rows.GetString(1),
                    rows.GetBoolean(2), rows.GetBoolean(3), rows.GetBoolean(4)));
            return result;
        }, token);
        if (columns.Count == 0) throw new TelemetryValidationException("The selected table is unavailable to this SQL profile.");
        return columns;
    }

    public async Task<SqlLogPreview> PreviewAsync(SqlLogMapping mapping, CancellationToken token)
    {
        var (confirmed, reader) = await OpenValidatedAsync(mapping, token);
        return new(confirmed, await reader.SearchAsync(new(Limit: 10), token), await reader.HighWaterAsync(token));
    }

    public async Task<ISqlLogReader> OpenAsync(SqlLogMapping? mapping, CancellationToken token) => mapping is null
        ? legacy : (await OpenValidatedAsync(mapping, token)).Reader;

    private async Task<(SqlLogMapping Mapping, ISqlLogReader Reader)> OpenValidatedAsync(SqlLogMapping mapping, CancellationToken token)
    {
        var destination = Destination(mapping.Target.Profile, mapping.Target.Database);
        if (mapping.Endpoint is not null && !mapping.Endpoint.Equals(destination.Profile.Endpoint, StringComparison.OrdinalIgnoreCase))
            throw new SqlLogUnavailableException("Source profile endpoint changed");
        var columns = await ReadColumnsAsync(destination.Connection, mapping.Target, token);
        var identifier = RequireColumn(columns, mapping.Identifier);
        if (identifier is not { Type: "int", IncreasingIdentity: true, Unique: true, Nullable: false })
            throw new TelemetryValidationException("The identifier must be a positive-increment int identity with a unique single-column key.");
        if (RequireColumn(columns, mapping.Timestamp).Type is not ("datetime" or "datetime2" or "smalldatetime"))
            throw new TelemetryValidationException("The timestamp must be a datetime, datetime2 or smalldatetime source column.");
        foreach (var column in new[] { mapping.Severity, mapping.Event, mapping.Classification, mapping.Message }.OfType<string>())
        {
            if (RequireColumn(columns, column).Type is not ("varchar" or "nvarchar" or "char" or "nchar" or "text" or "ntext"))
                throw new TelemetryValidationException("Severity and optional text mappings require compatible SQL text columns.");
        }
        if (string.IsNullOrWhiteSpace(mapping.Severity))
            throw new TelemetryValidationException("Choose a severity column.");
        var levels = mapping.Levels;
        if (levels is not null && (levels.Count is < 1 or > 20 ||
            levels.Any(pair => string.IsNullOrWhiteSpace(pair.Key) || pair.Key.Length > 80 || !Enum.IsDefined(pair.Value)) ||
            levels.Keys.Select(key => key.Trim().ToUpperInvariant()).Distinct().Count() != levels.Count))
            throw new TelemetryValidationException("Use up to 20 distinct, nonempty severity values.");
        if (mapping.ApprovedEvents is { } events && (events.Count > 20 ||
            events.Any(pair => pair.Key.Length is < 1 or > 160 || !SafeAlias(pair.Value))))
            throw new TelemetryValidationException("Approved event aliases must be short words, numbers, spaces, dashes or underscores.");
        var confirmed = mapping with
        {
            Endpoint = destination.Profile.Endpoint,
            Target = mapping.Target with { Profile = destination.Profile.Id, Database = destination.Database }
        };
        return (confirmed, new SqlApplicationLogReader(destination.Connection, confirmed));
    }

    private static SqlLogColumn RequireColumn(IReadOnlyList<SqlLogColumn> columns, string name) =>
        ValidIdentifier(name) && columns.SingleOrDefault(column => column.Name == name) is { } column
            ? column : throw new TelemetryValidationException("Select each mapped column from the discovered table.");

    private static bool ValidIdentifier(string? name) => name is { Length: > 0 and <= 128 } &&
        !string.IsNullOrWhiteSpace(name) && !name.Any(char.IsControl);
}
