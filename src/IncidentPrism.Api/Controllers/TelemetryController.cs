using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using IncidentPrism.Api.Security;
using IncidentPrism.Application.Telemetry;

namespace IncidentPrism.Api.Controllers;

[ApiController]
[Route("api/scopes/{scopeId:long}")]
[Authorize(Policy = RegistrySecurity.RegistryPolicy)]
[AutoValidateAntiforgeryToken]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class TelemetryController(TelemetryExplorer explorer) : ControllerBase
{
    [HttpGet("services")]
    public Task<IReadOnlyList<MonitoredService>> Services(long scopeId, CancellationToken token) =>
        explorer.ServicesAsync(scopeId, token);

    [HttpPost("services")]
    [ProducesResponseType<ProducerRegistration>(201)]
    [Authorize(Policy = RegistrySecurity.AdminPolicy)]
    public async Task<ActionResult<ProducerRegistration>> Register(long scopeId, ServiceRequest request, CancellationToken token) =>
        StatusCode(201, await explorer.RegisterAsync(scopeId, request.Namespace, request.Name, token));

    [HttpPut("services/{serviceId:long}")]
    [ProducesResponseType(204)]
    [Authorize(Policy = RegistrySecurity.AdminPolicy)]
    public async Task<IActionResult> SetEnabled(long scopeId, long serviceId, StatusRequest request, CancellationToken token)
    {
        await explorer.SetEnabledAsync(scopeId, serviceId, request.Enabled, token);
        return NoContent();
    }

    [HttpGet("logs")]
    public Task<TelemetryPage> Logs(long scopeId, [FromQuery] TelemetryQuery query, CancellationToken token) =>
        explorer.SearchAsync(scopeId, TelemetrySignal.Logs, query, null, token);

    [HttpGet("logs/{eventId}")]
    public async Task<ActionResult<TelemetryEvent>> Log(long scopeId, string eventId,
        [FromQuery] DateTimeOffset? from, [FromQuery] DateTimeOffset? to, CancellationToken token)
    {
        to ??= DateTimeOffset.UtcNow;
        var result = await explorer.SearchAsync(scopeId, TelemetrySignal.Logs,
            new(From: from ?? to.Value.AddDays(-1), To: to, Limit: 1), eventId, token);
        return result.Items.Count == 0 ? NotFound() : result.Items[0];
    }

    [HttpGet("traces")]
    public Task<TelemetryPage> Traces(long scopeId, [FromQuery] TelemetryQuery query, CancellationToken token) =>
        explorer.SearchAsync(scopeId, TelemetrySignal.Spans, query, null, token);

    [HttpGet("traces/{traceId}")]
    public async Task<ActionResult<TelemetryPage>> Trace(long scopeId, string traceId, [FromQuery] DateTimeOffset? from,
        [FromQuery] DateTimeOffset? to, [FromQuery] string? cursor, CancellationToken token)
    {
        var result = await explorer.SearchAsync(scopeId, TelemetrySignal.Spans,
            new(From: from, To: to, TraceId: traceId, Limit: 100, Cursor: cursor), null, token);
        return result.Items.Count == 0 && result.NextCursor is null ? NotFound() : result;
    }

    [HttpGet("exceptions")]
    public Task<TelemetryPage> Exceptions(long scopeId, [FromQuery] TelemetryQuery query, CancellationToken token) =>
        explorer.SearchAsync(scopeId, TelemetrySignal.Exceptions, query, null, token);

    public sealed record ServiceRequest([Required, StringLength(64)] string Namespace, [Required, StringLength(64)] string Name);
    public sealed record StatusRequest(bool Enabled);
}
