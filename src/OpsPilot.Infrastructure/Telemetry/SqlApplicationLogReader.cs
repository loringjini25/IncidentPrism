using System.Data;
using System.Globalization;
using Microsoft.Data.SqlClient;
using OpsPilot.Application.Telemetry;

namespace OpsPilot.Infrastructure.Telemetry;

public sealed class SqlApplicationLogReader : ISqlLogReader
{
    private readonly string? connection;
    private readonly string allowedCatalog;
    private readonly string? fixtureServer;
    private readonly KeyValuePair<string, string>[] events;

    private const string LevelSql = "CASE UPPER(TRIM([Level])) COLLATE Latin1_General_100_BIN2 WHEN 'INFO' THEN 1 WHEN 'ERROR' THEN 2 ELSE 0 END";
    private const string SortTime = "ISNULL([LoggedOnDate], CONVERT(datetime,'17530101',112))";
    private const string SelectRow = "[LogId],[LoggedOnDate]," + LevelSql;
    private static readonly DateTime MinDate = System.Data.SqlTypes.SqlDateTime.MinValue.Value;

    public SqlApplicationLogReader(string? connection, IReadOnlyDictionary<string, string>? approvedEvents = null)
        : this(connection, "SL_New", null, approvedEvents) { }

    internal static SqlApplicationLogReader ForFixture(string connection, IReadOnlyDictionary<string, string>? approvedEvents = null)
    {
        var fixture = new SqlConnectionStringBuilder(connection);
        if (!fixture.InitialCatalog.StartsWith("OpsPilot_Test_", StringComparison.Ordinal))
            throw new ArgumentException("A disposable SQL source database is required.", nameof(connection));
        return new(connection, fixture.InitialCatalog, fixture.DataSource, approvedEvents);
    }

    private SqlApplicationLogReader(string? connection, string allowedCatalog, string? fixtureServer,
        IReadOnlyDictionary<string, string>? approvedEvents)
    {
        this.connection = connection;
        this.allowedCatalog = allowedCatalog;
        this.fixtureServer = fixtureServer;
        events = (approvedEvents ?? new Dictionary<string, string>())
            .Where(pair => pair.Key.Length is > 0 and <= 160 && pair.Value.Length is > 0 and <= 80 &&
                pair.Value.All(character => char.IsAsciiLetterOrDigit(character) || character is ' ' or '-' or '_'))
            .OrderBy(pair => pair.Key, StringComparer.Ordinal).Take(20).ToArray();
    }

    public bool Configured => !string.IsNullOrWhiteSpace(connection);

    private SqlConnection CreateConnection()
    {
        if (!Configured) throw new SqlLogUnavailableException("Source connection unconfigured");
        try
        {
            var settings = new SqlConnectionStringBuilder(connection)
            {
                ApplicationIntent = ApplicationIntent.ReadOnly, ConnectTimeout = 5, ConnectRetryCount = 0,
                ApplicationName = "OpsPilot SQL log reader", MultipleActiveResultSets = false
            };
            if (!settings.InitialCatalog.Equals(allowedCatalog, StringComparison.OrdinalIgnoreCase) ||
                (settings.DataSource != fixtureServer &&
                    settings.DataSource is not ("localhost" or "lpc:localhost" or "127.0.0.1")) ||
                !string.IsNullOrEmpty(settings.AttachDBFilename))
                throw new SqlLogUnavailableException("Source connection outside allowlist");
            return new(settings.ConnectionString);
        }
        catch (ArgumentException) { throw new SqlLogUnavailableException("Source connection invalid"); }
    }

    private async Task<T> ReadAsync<T>(string sql, Action<SqlCommand>? bind, Func<SqlDataReader, Task<T>> read,
        CancellationToken token)
    {
        await using var connection = CreateConnection();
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

    public Task<int> HighWaterAsync(CancellationToken token) =>
        ReadAsync("SELECT ISNULL(MAX(LogId),0) FROM dbo.Logs", null, async rows =>
        {
            await rows.ReadAsync(token);
            return rows.GetInt32(0);
        }, token);

    public Task<SqlLogRow?> GetAsync(int logId, CancellationToken token) =>
        ReadAsync($"SELECT {SelectRow},{EventSql()} FROM dbo.Logs WHERE LogId=@id", cmd =>
        {
            Add(cmd, "@id", SqlDbType.Int, logId);
            BindEvents(cmd);
        }, async rows => await rows.ReadAsync(token) ? Row(rows) : null, token);

    public Task<IReadOnlyList<SqlLogRow>> BatchAsync(int after, int through, int limit, CancellationToken token) =>
        ReadAsync($"SELECT TOP (@limit) {SelectRow},{EventSql()} FROM dbo.Logs WHERE LogId>@after AND LogId<=@through ORDER BY LogId",
            cmd =>
            {
                Add(cmd, "@after", SqlDbType.Int, after);
                Add(cmd, "@through", SqlDbType.Int, through);
                Add(cmd, "@limit", SqlDbType.Int, limit);
                BindEvents(cmd);
            }, rows => RowsAsync(rows, token), token);

    public async Task<SqlLogPage> SearchAsync(SqlLogQuery query, CancellationToken token)
    {
        if (query.Limit is < 1 or > 100 || !Enum.IsDefined(query.Order) ||
            query.Level is { } level && !Enum.IsDefined(level) || query.EventName?.Length > 80 || query.Text?.Length > 80 ||
            query.From?.Kind is DateTimeKind.Utc or DateTimeKind.Local ||
            query.To?.Kind is DateTimeKind.Utc or DateTimeKind.Local ||
            query.From < MinDate || query.To < MinDate || query.From >= query.To ||
            query.From > System.Data.SqlTypes.SqlDateTime.MaxValue.Value || query.To > System.Data.SqlTypes.SqlDateTime.MaxValue.Value)
            throw new TelemetryValidationException("Invalid SQL log filters.");
        var (cursorId, cursorTime) = Decode(query.Cursor, query.Order);
        var order = query.Order == SqlLogOrder.Identifier ? "LogId DESC" : $"{SortTime} DESC,LogId DESC";
        var next = query.Order == SqlLogOrder.Identifier ? "LogId < @cursorId" :
            $"({SortTime} < @cursorTime OR ({SortTime} = @cursorTime AND LogId < @cursorId))";
        var result = await ReadAsync($"""
            SELECT TOP (@limit) {SelectRow},e.SafeEvent
            FROM dbo.Logs CROSS APPLY (VALUES ({EventSql()})) AS e(SafeEvent)
            WHERE (@from IS NULL OR LoggedOnDate>=@from) AND (@to IS NULL OR LoggedOnDate<@to)
            AND (@level IS NULL OR ({LevelSql})=@level)
            AND (@event IS NULL OR e.SafeEvent=@event)
            AND (@text IS NULL OR CHARINDEX(@text,e.SafeEvent)>0 OR CHARINDEX(@text,CONVERT(varchar(12),LogId))>0)
            AND (@cursorId IS NULL OR {next})
            ORDER BY {order}
            """, cmd =>
        {
            Add(cmd, "@limit", SqlDbType.Int, query.Limit + 1);
            Add(cmd, "@from", SqlDbType.DateTime, query.From);
            Add(cmd, "@to", SqlDbType.DateTime, query.To);
            Add(cmd, "@level", SqlDbType.Int, (int?)query.Level);
            Add(cmd, "@event", SqlDbType.NVarChar, query.EventName, 80);
            Add(cmd, "@text", SqlDbType.NVarChar, query.Text, 80);
            Add(cmd, "@cursorId", SqlDbType.Int, cursorId);
            if (query.Order == SqlLogOrder.Timestamp) Add(cmd, "@cursorTime", SqlDbType.DateTime, cursorTime);
            BindEvents(cmd);
        }, rows => RowsAsync(rows, token), token);
        var page = result.Take(query.Limit).ToArray();
        return new(page, result.Count > query.Limit ? Encode(page[^1], query.Order) : null);
    }

    public Task<SqlLogTotals> TotalsAsync(CancellationToken token) => ReadAsync($"""
        SELECT COUNT_BIG(*), COUNT_BIG(CASE WHEN ({LevelSql})=1 THEN 1 END),
            COUNT_BIG(CASE WHEN ({LevelSql})=2 THEN 1 END),MAX(LogId),MAX(LoggedOnDate) FROM dbo.Logs;
        SELECT TOP (90) CONVERT(date,LoggedOnDate),COUNT_BIG(*),COUNT_BIG(CASE WHEN ({LevelSql})=2 THEN 1 END)
        FROM dbo.Logs WHERE LoggedOnDate IS NOT NULL GROUP BY CONVERT(date,LoggedOnDate) ORDER BY 1 DESC;
        """, null, async rows =>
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
        return new SqlLogTotals(total, info, errors, total-info-errors, last, lastTime, days);
    }, token);

    private string EventSql()
    {
        var fallback = $"CASE ({LevelSql}) WHEN 2 THEN N'Application Log Error' WHEN 1 THEN N'Application Log Information' ELSE N'Unclassified Log' END";
        return events.Length == 0 ? fallback : "CASE [Event] COLLATE Latin1_General_100_BIN2 " +
            string.Join(' ', events.Select((_, index) => $"WHEN @eventValue{index} THEN @eventLabel{index}")) + $" ELSE {fallback} END";
    }

    private void BindEvents(SqlCommand command)
    {
        var index = 0;
        foreach (var (value, label) in events)
        {
            Add(command, $"@eventValue{index}", SqlDbType.VarChar, value, 160);
            Add(command, $"@eventLabel{index++}", SqlDbType.NVarChar, label, 80);
        }
    }

    private static void Add(SqlCommand command, string name, SqlDbType type, object? value, int size = 0) =>
        command.Parameters.Add(name, type, size).Value = value ?? DBNull.Value;

    private static SqlLogRow Row(SqlDataReader row) => new(row.GetInt32(0),
        row.IsDBNull(1) ? null : row.GetDateTime(1), (SqlLogLevel)row.GetInt32(2), row.GetString(3));

    private static async Task<IReadOnlyList<SqlLogRow>> RowsAsync(SqlDataReader rows, CancellationToken token)
    {
        var result = new List<SqlLogRow>();
        while (await rows.ReadAsync(token)) result.Add(Row(rows));
        return result;
    }

    private static string Encode(SqlLogRow row, SqlLogOrder order) => FormattableString.Invariant(
        $"{(int)order}.{row.LogId}.{(row.LoggedOnDate ?? MinDate).Ticks}");

    private static (int?, DateTime?) Decode(string? cursor, SqlLogOrder order)
    {
        if (cursor is null) return (null, null);
        var parts = cursor.Length <= 40 ? cursor.Split('.') : [];
        if (parts.Length != 3 || parts[0] != ((int)order).ToString(CultureInfo.InvariantCulture) ||
            !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var id) || id <= 0 ||
            !long.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out var ticks) ||
            ticks < MinDate.Ticks || ticks > System.Data.SqlTypes.SqlDateTime.MaxValue.Value.Ticks)
            throw new TelemetryValidationException("Invalid SQL log cursor.");
        return (id, new DateTime(ticks, DateTimeKind.Unspecified));
    }
}
