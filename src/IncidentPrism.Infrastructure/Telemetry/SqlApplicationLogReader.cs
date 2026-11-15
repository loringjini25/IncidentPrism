using System.Data;
using System.Globalization;
using Microsoft.Data.SqlClient;
using IncidentPrism.Application.Telemetry;

namespace IncidentPrism.Infrastructure.Telemetry;

public sealed class SqlApplicationLogReader : ISqlLogReader
{
    private readonly Func<string> connect;
    private readonly string table;
    private readonly string id;
    private readonly string time;
    private readonly string level;
    private readonly string approvedEvent;
    private readonly string classification;
    private readonly KeyValuePair<string, SqlLogLevel>[] levels;
    private readonly KeyValuePair<string, string>[] events;

    public SqlApplicationLogReader(string? connection, IReadOnlyDictionary<string, string>? approvedEvents = null)
        : this(() => LegacyConnection(connection, "SL_New", null), !string.IsNullOrWhiteSpace(connection),
            LegacyMapping("SL_New", approvedEvents)) { }

    internal static SqlLogMapping LegacyMapping(string database, IReadOnlyDictionary<string, string>? events = null) =>
        new(new("legacy", database, "dbo", "Logs"), "LogId", "LoggedOnDate", "Level", Event: "Event", ApprovedEvents: events);

    internal static SqlApplicationLogReader ForFixture(string connection, IReadOnlyDictionary<string, string>? approvedEvents = null)
    {
        var fixture = new SqlConnectionStringBuilder(connection);
        if (!fixture.InitialCatalog.StartsWith("OpsPilot_Test_", StringComparison.Ordinal))
            throw new ArgumentException("A disposable SQL source database is required.", nameof(connection));
        return new(() => LegacyConnection(connection, fixture.InitialCatalog, fixture.DataSource), true,
            LegacyMapping(fixture.InitialCatalog, approvedEvents));
    }

    // Only the profile catalog calls this after inspecting and validating the approved table's metadata.
    internal SqlApplicationLogReader(string connection, SqlLogMapping mapping) : this(() => connection, true, mapping) { }

    private SqlApplicationLogReader(Func<string> connect, bool configured, SqlLogMapping mapping)
    {
        this.connect = connect;
        Configured = configured;
        table = $"{Quote(mapping.Target.Schema)}.{Quote(mapping.Target.Table)}";
        id = "src." + Quote(mapping.Identifier);
        time = "src." + Quote(mapping.Timestamp);
        levels = (mapping.Levels ?? new Dictionary<string, SqlLogLevel>
            { ["INFO"] = SqlLogLevel.Information, ["ERROR"] = SqlLogLevel.Error })
            .OrderBy(item => item.Key, StringComparer.Ordinal).ToArray();
        events = (mapping.ApprovedEvents ?? new Dictionary<string, string>())
            .Where(pair => pair.Key.Length is > 0 and <= 160 && SafeAlias(pair.Value))
            .OrderBy(pair => pair.Key, StringComparer.Ordinal).Take(20).ToArray();
        var severity = $"UPPER(TRIM(CONVERT(nvarchar(max),src.{Quote(mapping.Severity)}) COLLATE Latin1_General_100_BIN2))";
        level = levels.Length == 0 ? "CONVERT(int,0)" : "CASE " + severity + " " +
            string.Join(' ', levels.Select((_, index) => $"WHEN @levelKey{index} THEN @levelResult{index}")) + " ELSE 0 END";
        var fallback = $"CASE ({level}) WHEN 2 THEN N'Application Log Error' WHEN 1 THEN N'Application Log Information' ELSE N'Unclassified Log' END";
        var alternatives = new[] { mapping.Event, mapping.Classification }.OfType<string>().Distinct().Select(column =>
            $"CASE CONVERT(nvarchar(max),src.{Quote(column)}) COLLATE Latin1_General_100_BIN2 " +
            string.Join(' ', events.Select((_, index) => $"WHEN @eventKey{index} THEN @eventLabel{index}")) + " END");
        var aliases = events.Length == 0 ? [] : alternatives.ToArray();
        approvedEvent = aliases.Length switch
        {
            0 => "CONVERT(nvarchar(80),NULL)", 1 => aliases[0], _ => "COALESCE(" + string.Join(',', aliases) + ")"
        };
        classification = "COALESCE(" + approvedEvent + "," + fallback + ")";
    }

    public bool Configured { get; }

    internal static bool SafeAlias(string? value) => value is { Length: > 0 and <= 80 } &&
        value.All(character => char.IsAsciiLetterOrDigit(character) || character is ' ' or '-' or '_');

    internal static string Quote(string identifier) => "[" + identifier.Replace("]", "]]", StringComparison.Ordinal) + "]";

    internal static SqlConnectionStringBuilder Harden(string connection)
    {
        try
        {
            var settings = new SqlConnectionStringBuilder(connection)
            {
                ApplicationIntent = ApplicationIntent.ReadOnly, ConnectTimeout = 5, ConnectRetryCount = 0,
                ApplicationName = "OpsPilot SQL log reader", MultipleActiveResultSets = false, Enlist = false
            };
            if (!string.IsNullOrEmpty(settings.AttachDBFilename) || !string.IsNullOrEmpty(settings.FailoverPartner))
                throw new SqlLogUnavailableException("Source connection outside allowlist");
            return settings;
        }
        catch (ArgumentException) { throw new SqlLogUnavailableException("Source connection invalid"); }
    }

    private static string LegacyConnection(string? connection, string database, string? fixtureServer)
    {
        if (string.IsNullOrWhiteSpace(connection)) throw new SqlLogUnavailableException("Source connection unconfigured");
        var settings = Harden(connection);
        if (!settings.InitialCatalog.Equals(database, StringComparison.OrdinalIgnoreCase) ||
            (settings.DataSource != fixtureServer && settings.DataSource is not ("localhost" or "lpc:localhost" or "127.0.0.1")))
            throw new SqlLogUnavailableException("Source connection outside allowlist");
        return settings.ConnectionString;
    }

    internal static async Task<T> QueryAsync<T>(string connectionString, string sql, Action<SqlCommand>? bind,
        Func<SqlDataReader, Task<T>> read, CancellationToken token)
    {
        await using var connection = new SqlConnection(connectionString);
        try
        {
            await connection.OpenAsync(token);
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            command.CommandTimeout = 5;
            bind?.Invoke(command);
            await using var reader = await command.ExecuteReaderAsync(token);
            return await read(reader);
        }
        catch (SqlException error)
        {
            throw new SqlLogUnavailableException(error.Number switch
            {
                -2 => "Source query timed out",
                229 or 916 or 18456 => "Source permission denied",
                _ => "Source database unavailable"
            });
        }
        catch (InvalidOperationException) { throw new SqlLogUnavailableException("Source database unavailable"); }
    }

    private Task<T> ReadAsync<T>(string sql, Action<SqlCommand>? bind, Func<SqlDataReader, Task<T>> read,
        CancellationToken token) => QueryAsync(connect(), sql, bind, read, token);

    public Task<int> HighWaterAsync(CancellationToken token) =>
        ReadAsync($"SELECT ISNULL(MAX({id}),0) FROM {table} AS src", null, async rows =>
        {
            await rows.ReadAsync(token);
            return rows.GetInt32(0);
        }, token);

    public Task<SqlLogRow?> GetAsync(int logId, CancellationToken token) =>
        ReadAsync($"SELECT {id},{time},{level},{approvedEvent} FROM {table} AS src WHERE {id}=@id", cmd =>
        {
            Parameter(cmd, "@id", SqlDbType.Int, logId);
            BindMappings(cmd);
        }, async rows => await rows.ReadAsync(token) ? Row(rows) : null, token);

    public Task<IReadOnlyList<SqlLogRow>> BatchAsync(int after, int through, int limit, CancellationToken token) =>
        ReadAsync($"SELECT TOP (@limit) {id},{time},{level},{approvedEvent} FROM {table} AS src WHERE {id}>@after AND {id}<=@through ORDER BY {id}",
            cmd =>
            {
                Parameter(cmd, "@after", SqlDbType.Int, after);
                Parameter(cmd, "@through", SqlDbType.Int, through);
                Parameter(cmd, "@limit", SqlDbType.Int, limit);
                BindMappings(cmd);
            }, rows => RowsAsync(rows, token), token);

    public async Task<SqlLogPage> SearchAsync(SqlLogQuery query, CancellationToken token)
    {
        if (query.Limit is < 1 or > 100 || !Enum.IsDefined(query.Order) ||
            query.Level is { } filter && !Enum.IsDefined(filter) || query.EventName?.Length > 80 || query.Text?.Length > 80 ||
            query.From?.Kind is DateTimeKind.Utc or DateTimeKind.Local || query.To?.Kind is DateTimeKind.Utc or DateTimeKind.Local ||
            query.From >= query.To)
            throw new TelemetryValidationException("Invalid SQL log filters.");
        var (cursorId, cursorTime) = Decode(query.Cursor, query.Order);
        var order = query.Order == SqlLogOrder.Identifier ? $"{id} DESC" : $"{time} DESC,{id} DESC";
        var next = query.Order == SqlLogOrder.Identifier ? $"{id} < @cursorId" :
            $"(({time} IS NULL AND (@cursorTime IS NOT NULL OR {id} < @cursorId)) OR " +
            $"{time} < @cursorTime OR ({time} = @cursorTime AND {id} < @cursorId))";
        var alias = "[opspilot_safe]";
        // Keep actual source columns qualified to avoid colliding with the internal alias.
        var result = await ReadAsync($"""
            SELECT TOP (@limit) {id},{time},{level},{approvedEvent}
            FROM {table} AS src CROSS APPLY (VALUES ({classification})) AS safe({alias})
            WHERE (@from IS NULL OR {time}>=@from) AND (@to IS NULL OR {time}<@to)
            AND (@level IS NULL OR ({level})=@level)
            AND (@event IS NULL OR safe.{alias}=@event)
            AND (@text IS NULL OR CHARINDEX(@text,safe.{alias})>0 OR CHARINDEX(@text,CONVERT(varchar(12),{id}))>0)
            AND (@cursorId IS NULL OR {next})
            ORDER BY {order}
            """, cmd =>
        {
            Parameter(cmd, "@limit", SqlDbType.Int, query.Limit + 1);
            Parameter(cmd, "@from", SqlDbType.DateTime2, query.From);
            Parameter(cmd, "@to", SqlDbType.DateTime2, query.To);
            Parameter(cmd, "@level", SqlDbType.Int, (int?)query.Level);
            Parameter(cmd, "@event", SqlDbType.NVarChar, query.EventName, 80);
            Parameter(cmd, "@text", SqlDbType.NVarChar, query.Text, 80);
            Parameter(cmd, "@cursorId", SqlDbType.Int, cursorId);
            if (query.Order == SqlLogOrder.Timestamp) Parameter(cmd, "@cursorTime", SqlDbType.DateTime2, cursorTime);
            BindMappings(cmd);
        }, rows => RowsAsync(rows, token), token);
        var page = result.Take(query.Limit).ToArray();
        return new(page, result.Count > query.Limit ? Encode(page[^1], query.Order) : null);
    }

    public Task<SqlLogTotals> TotalsAsync(CancellationToken token) => ReadAsync($"""
        SELECT COUNT_BIG(*), COUNT_BIG(CASE WHEN ({level})=1 THEN 1 END),
            COUNT_BIG(CASE WHEN ({level})=2 THEN 1 END),MAX({id}),MAX({time}) FROM {table} AS src;
        SELECT TOP (90) CONVERT(date,{time}),COUNT_BIG(*),COUNT_BIG(CASE WHEN ({level})=2 THEN 1 END)
        FROM {table} AS src WHERE {time} IS NOT NULL GROUP BY CONVERT(date,{time}) ORDER BY 1 DESC;
        """, BindMappings, async rows =>
    {
        await rows.ReadAsync(token);
        var total = rows.GetInt64(0);
        var info = rows.GetInt64(1);
        var errors = rows.GetInt64(2);
        int? last = rows.IsDBNull(3) ? null : rows.GetInt32(3);
        DateTime? lastTime = rows.IsDBNull(4) ? null : rows.GetDateTime(4);
        var days = new List<SqlLogDaily>();
        await rows.NextResultAsync(token);
        while (await rows.ReadAsync(token)) days.Add(new(rows.GetDateTime(0), rows.GetInt64(1), rows.GetInt64(2)));
        return new SqlLogTotals(total, info, errors, total - info - errors, last, lastTime, days);
    }, token);

    private void BindMappings(SqlCommand command)
    {
        for (var index = 0; index < levels.Length; index++)
        {
            var pair = levels[index];
            Parameter(command, $"@levelKey{index}", SqlDbType.NVarChar, pair.Key.Trim().ToUpperInvariant(), 80);
            Parameter(command, $"@levelResult{index}", SqlDbType.Int, (int)pair.Value);
        }
        for (var index = 0; index < events.Length; index++)
        {
            var pair = events[index];
            Parameter(command, $"@eventKey{index}", SqlDbType.NVarChar, pair.Key, 160);
            Parameter(command, $"@eventLabel{index}", SqlDbType.NVarChar, pair.Value, 80);
        }
    }

    internal static void Parameter(SqlCommand command, string name, SqlDbType type, object? value, int size = 0) =>
        command.Parameters.Add(name, type, size).Value = value ?? DBNull.Value;

    private static SqlLogRow Row(SqlDataReader row) => new(row.GetInt32(0),
        row.IsDBNull(1) ? null : row.GetDateTime(1), (SqlLogLevel)row.GetInt32(2), row.IsDBNull(3) ? null : row.GetString(3));

    private static async Task<IReadOnlyList<SqlLogRow>> RowsAsync(SqlDataReader rows, CancellationToken token)
    {
        var result = new List<SqlLogRow>();
        while (await rows.ReadAsync(token)) result.Add(Row(rows));
        return result;
    }

    private static string Encode(SqlLogRow row, SqlLogOrder order) => FormattableString.Invariant(
        $"{(int)order}.{row.LogId}.{row.LoggedOnDate?.Ticks ?? -1}");

    private static (int?, DateTime?) Decode(string? cursor, SqlLogOrder order)
    {
        if (cursor is null) return (null, null);
        var parts = cursor.Length <= 40 ? cursor.Split('.') : [];
        if (parts.Length != 3 || parts[0] != ((int)order).ToString(CultureInfo.InvariantCulture) ||
            !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var id) || id <= 0 ||
            !long.TryParse(parts[2], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var ticks) ||
            ticks < -1 || ticks > DateTime.MaxValue.Ticks)
            throw new TelemetryValidationException("Invalid SQL log cursor.");
        return (id, ticks == -1 ? null : new DateTime(ticks, DateTimeKind.Unspecified));
    }
}
