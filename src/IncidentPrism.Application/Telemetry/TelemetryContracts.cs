using IncidentPrism.Application.Access;
using IncidentPrism.Application.Registry;

namespace IncidentPrism.Application.Telemetry;

public sealed record MonitoredService(long ServiceRegistrationId, long ScopeId, string Namespace, string Name, bool Enabled);
public sealed record ProducerRegistration(MonitoredService Service, string Token);
public sealed record ProducerBinding(MonitoredService Service, string EnvironmentCode);

public interface IServiceRegistry
{
    Task<IReadOnlyList<MonitoredService>> ListAsync(long scopeId, CancellationToken token);
    Task<ProducerRegistration> CreateAsync(long actorId, long scopeId, string serviceNamespace, string name, CancellationToken token);
    Task SetEnabledAsync(long actorId, long scopeId, long serviceId, bool enabled, CancellationToken token);
    Task<ProducerBinding?> ResolveProducerAsync(string credentialHash, CancellationToken token);
    Task<bool> CanReadScopeAsync(RegistryActor actor, long scopeId, CancellationToken token);
}

public enum TelemetrySignal { Logs, Spans, Exceptions, Detection }
public enum TelemetrySeverity { Verbose, Debug, Information, Warning, Error, Fatal }
public sealed record TelemetryQuery(DateTimeOffset? From = null, DateTimeOffset? To = null,
    long? ServiceId = null, TelemetrySeverity? Severity = null, string? TraceId = null,
    string? ExceptionType = null, int Limit = 30, string? Cursor = null, string? Text = null, string? Failure = null);
public sealed record TelemetryEvent(string Id, DateTimeOffset Timestamp, DateTimeOffset? Start,
    long ServiceId, string Service, string Severity, string Message, string? TraceId, string? SpanId,
    string? ParentSpanId, IReadOnlyDictionary<string, string> Properties);
public sealed record TelemetryPage(IReadOnlyList<TelemetryEvent> Items, string? NextCursor);

public interface ITelemetryStore
{
    Task<TelemetryPage> SearchAsync(long scopeId, TelemetrySignal signal, TelemetryQuery query,
        string? eventId, CancellationToken token);
}

public sealed class TelemetryUnavailableException : Exception;
public sealed class TelemetryValidationException(string message) : Exception(message);

public sealed class TelemetryExplorer(ICurrentRegistryActor currentActor, IServiceRegistry registry,
    ITelemetryStore telemetry, TimeProvider clock)
{
    public async Task<IReadOnlyList<MonitoredService>> ServicesAsync(long scopeId, CancellationToken token)
    {
        await RequireScopeAsync(scopeId, token);
        return await registry.ListAsync(scopeId, token);
    }

    public async Task<ProducerRegistration> RegisterAsync(long scopeId, string serviceNamespace, string name, CancellationToken token) =>
        await registry.CreateAsync(await RequireAdminAsync(token), scopeId,
            RegistryIdentifier.Normalize(serviceNamespace, nameof(serviceNamespace)),
            RegistryIdentifier.Normalize(name, nameof(name)), token);

    public async Task SetEnabledAsync(long scopeId, long id, bool enabled, CancellationToken token) =>
        await registry.SetEnabledAsync(await RequireAdminAsync(token), scopeId, id, enabled, token);

    public async Task<TelemetryPage> SearchAsync(long scopeId, TelemetrySignal signal, TelemetryQuery query,
        string? eventId, CancellationToken token)
    {
        await RequireScopeAsync(scopeId, token);
        return await telemetry.SearchAsync(scopeId, signal, Validate(query, eventId), eventId, token);
    }

    private TelemetryQuery Validate(TelemetryQuery query, string? eventId)
    {
        var to = (query.To ?? clock.GetUtcNow()).ToUniversalTime();
        var from = (query.From ?? to.AddHours(-1)).ToUniversalTime();
        if (from >= to || to - from > TimeSpan.FromDays(1) || to > clock.GetUtcNow().AddMinutes(5))
            throw new TelemetryValidationException("Choose a UTC range of up to 24 hours.");
        if (query.Limit is < 1 or > 100 || query.ServiceId is <= 0)
            throw new TelemetryValidationException("Use a positive service ID and a page size from 1 to 100.");
        if (query.Severity is { } severity && !Enum.IsDefined(severity))
            throw new TelemetryValidationException("Unknown severity.");
        if (query.TraceId is { } trace && (trace.Length != 32 || !trace.All(Uri.IsHexDigit) || trace.All(c => c == '0')))
            throw new TelemetryValidationException("Use a 32-character hexadecimal trace ID.");
        if (new[] { query.Cursor, eventId }.Any(id => id is not null && !IsEventId(id)))
            throw new TelemetryValidationException("Invalid event identifier.");
        if (query.ExceptionType is { } type && (type.Length is < 1 or > 120 || !type.All(c =>
            char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '+' or '`')))
            throw new TelemetryValidationException("Invalid exception type.");
        if (query.Text is { } text && (text.Length is < 1 or > 80 || text.Any(c =>
            !char.IsAsciiLetterOrDigit(c) && c is not (' ' or '.' or '_' or '-'))))
            throw new TelemetryValidationException("Search text accepts up to 80 letters, digits, spaces, dots, underscores, or hyphens.");
        return query with { From = from, To = to, TraceId = query.TraceId?.ToLowerInvariant() };
    }

    private static bool IsEventId(string id) => id.StartsWith("event-", StringComparison.Ordinal)
        && id.Length is > 6 and <= 100 && id.Skip(6).All(Uri.IsHexDigit);

    private async Task RequireScopeAsync(long id, CancellationToken token)
    {
        var actor = await currentActor.GetAsync(token);
        if (actor is null || !await registry.CanReadScopeAsync(actor, id, token))
            throw new RegistryException(RegistryFailure.NotFound, "Scope not found.");
    }

    private async Task<long> RequireAdminAsync(CancellationToken token) =>
        await currentActor.GetAsync(token) is { IsAdmin: true } actor ? actor.UserId
            : throw new RegistryException(RegistryFailure.Forbidden, "Platform administrator access is required.");
}
