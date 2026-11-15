using System.Globalization;
using Microsoft.Extensions.Options;
using Newtonsoft.Json.Linq;
using IncidentPrism.Application.Telemetry;
using Seq.Api;
using Seq.Api.Client;
using Seq.Api.Model.Events;
using Seq.Api.Model.Shared;

namespace IncidentPrism.Infrastructure.Telemetry;

public sealed class SeqSettings
{
    public string? Url { get; set; }
    public string? ReadKey { get; set; }

    public static bool ValidEndpoint(string? url, string? privateHost = null) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && (uri.Scheme == "https" ||
            (uri.Scheme == "http" && (uri.IsLoopback || uri.Host == privateHost)))
        && uri.UserInfo.Length == 0 && uri.Query.Length == 0 && uri.Fragment.Length == 0;
}

public sealed class SeqTelemetryStore(IOptions<SeqSettings> settings) : ITelemetryStore
{
    private static readonly HashSet<string> AllowedProperties =
    [
        "http.request.method", "http.response.status_code", "exception.type", "scenario", "opspilot.span.status",
        "opspilot.failure", "opspilot.operation", SqlLogIdentity.SourceProperty, SqlLogIdentity.LogIdProperty, SqlLogIdentity.EventProperty
    ];

    public async Task<TelemetryPage> SearchAsync(long scopeId, TelemetrySignal signal, TelemetryQuery query,
        string? eventId, CancellationToken token)
    {
        var config = settings.Value;
        if (string.IsNullOrWhiteSpace(config.Url) || string.IsNullOrWhiteSpace(config.ReadKey))
            throw new TelemetryUnavailableException();

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(5));
        using var connection = new SeqConnection(config.Url, config.ReadKey,
            cookies => new HttpClientHandler { AllowAutoRedirect = false, CookieContainer = cookies });
        try
        {
            var result = await connection.Events.PageAsync(filter: BuildFilter(scopeId, signal, query, eventId),
                count: query.Limit, afterId: query.Cursor, render: true,
                fromDateUtc: query.From!.Value.UtcDateTime, toDateUtc: query.To!.Value.UtcDateTime,
                shortCircuitAfter: 200_000, cancellationToken: deadline.Token);
            var items = result.Events.Where(item => Resource(item, "opspilot.scope") ==
                    scopeId.ToString(CultureInfo.InvariantCulture))
                .Take(query.Limit).Select(Map).ToArray();
            var cursor = result.Statistics.Status == ResultSetStatus.Complete ? null : result.Statistics.LastReadEventId;
            if (signal == TelemetrySignal.Detection && result.Statistics.Status != ResultSetStatus.Complete && cursor is null)
                throw new TelemetryUnavailableException();
            return new TelemetryPage(items, cursor);
        }
        catch (Exception error) when (!token.IsCancellationRequested &&
            error is HttpRequestException or OperationCanceledException or SeqApiException
                or Newtonsoft.Json.JsonException or FormatException)
        {
            throw new TelemetryUnavailableException();
        }
    }

    private static string BuildFilter(long scopeId, TelemetrySignal signal, TelemetryQuery query, string? eventId)
    {
        var clauses = new List<string>
        {
            $"@Resource.opspilot.scope = '{scopeId.ToString(CultureInfo.InvariantCulture)}'",
            signal == TelemetrySignal.Spans ? "@Start is not null" : "@Start is null"
        };
        if (signal == TelemetrySignal.Exceptions) clauses.Add("@Exception is not null");
        if (signal == TelemetrySignal.Detection)
        {
            var failure = query.Failure switch
            {
                "http-500" => "http-500", "sql-timeout" => "sql-timeout", "database-connection" => "database-connection",
                _ => throw new ArgumentException("Unknown detection category.")
            };
            clauses.Add($"@Properties.opspilot.failure = '{failure}'");
        }
        if (query.ServiceId is { } service) clauses.Add($"@Resource.opspilot.service = '{service.ToString(CultureInfo.InvariantCulture)}'");
        if (query.Severity is { } severity) clauses.Add($"@Level = '{severity}'");
        if (query.TraceId is { } trace) clauses.Add($"@TraceId = '{trace}'");
        if (query.ExceptionType is { } type) clauses.Add($"@Exception = '{type.Replace("'", "''", StringComparison.Ordinal)}'");
        if (query.Text is { } text) clauses.Add($"Contains(@Message, '{text.Replace("'", "''", StringComparison.Ordinal)}')");
        if (eventId is not null) clauses.Add($"@Id = '{eventId.Replace("'", "''", StringComparison.Ordinal)}'");
        return string.Join(" and ", clauses);
    }

    private static TelemetryEvent Map(EventEntity item)
    {
        var properties = new Dictionary<string, string>();
        foreach (var name in AllowedProperties)
        {
            if (ReadProperty(item.Properties, name) is { } value)
                properties.TryAdd(name, Clip(value, 120));
        }
        if (item.Exception is { } exception) properties["exception.type"] = Clip(exception, 120);

        _ = long.TryParse(Resource(item, "opspilot.service"), CultureInfo.InvariantCulture, out var service);
        var timestamp = DateTimeOffset.Parse(item.Timestamp, CultureInfo.InvariantCulture).ToUniversalTime();
        DateTimeOffset? start = item.Start is null ? null : DateTimeOffset.Parse(item.Start, CultureInfo.InvariantCulture).ToUniversalTime();
        return new TelemetryEvent(item.Id, timestamp, start, service, Clip(Resource(item, "service.name"), 64),
            item.Level ?? "Information", Clip(item.RenderedMessage, 160),
            item.TraceId, item.SpanId, item.ParentId, properties);
    }

    private static string? Resource(EventEntity item, string name) =>
        ReadProperty(item.Resource, name);

    private static string? ReadProperty(IEnumerable<EventPropertyPart>? properties, string name)
    {
        var direct = properties?.FirstOrDefault(property => property.Name == name)?.Value;
        if (direct is not null) return direct.ToString();
        var path = name.Split('.');
        var value = properties?.FirstOrDefault(property => property.Name == path[0])?.Value;
        foreach (var segment in path.Skip(1))
            value = value is JObject nested ? nested[segment] : null;
        return value is JValue scalar ? scalar.Value?.ToString() : null;
    }

    private static string Clip(string? value, int limit) => value is null ? "" : value[..Math.Min(value.Length, limit)];
}
