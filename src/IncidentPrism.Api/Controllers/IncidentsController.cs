using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using IncidentPrism.Api.Incidents;
using IncidentPrism.Api.Security;
using IncidentPrism.Application.Access;
using IncidentPrism.Application.Incidents;
using IncidentPrism.Application.Registry;
using IncidentPrism.Application.Telemetry;

namespace IncidentPrism.Api.Controllers;

[ApiController]
[Route("api/scopes/{scopeId:long}/incidents")]
[Authorize(Policy = RegistrySecurity.RegistryPolicy)]
[AutoValidateAntiforgeryToken]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class IncidentsController(IncidentManagement incidents, DetectionMonitor monitor, TelemetryExplorer telemetry,
    TimeProvider clock) : ControllerBase
{
    [HttpGet]
    public Task<IncidentList> List(long scopeId, [FromQuery] IncidentFilter filter, CancellationToken token) =>
        incidents.ListAsync(scopeId, filter, token);

    [HttpGet("dashboard")]
    public async Task<ScopeDashboard> Dashboard(long scopeId, CancellationToken token)
    {
        var summary = await incidents.DashboardAsync(scopeId, token);
        var now = clock.GetUtcNow();
        var hours = Enumerable.Range(0, 6).Select(index => now.AddHours(index - 6)).ToArray();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(8));
        var queryToken = deadline.Token;
        try
        {
            var recent = await telemetry.SearchAsync(scopeId, TelemetrySignal.Logs, new(From: now.AddHours(-1), To: now, Limit: 1), null, queryToken);
            var exceptions = await telemetry.SearchAsync(scopeId, TelemetrySignal.Exceptions, new(From: hours[0], To: now, Limit: 100), null, queryToken);
            var error = await telemetry.SearchAsync(scopeId, TelemetrySignal.Logs,
                new(From: now.AddHours(-1), To: now, Severity: TelemetrySeverity.Error, Limit: 1), null, queryToken);
            var fatal = error.Items.Count == 0 ? await telemetry.SearchAsync(scopeId, TelemetrySignal.Logs,
                new(From: now.AddHours(-1), To: now, Severity: TelemetrySeverity.Fatal, Limit: 1), null, queryToken) : error;
            var state = error.Items.Count > 0 || fatal.Items.Count > 0 ? "Failing · recent errors observed"
                : new[] { recent, error, fatal }.Any(result => result.NextCursor is not null) ? "Telemetry status unknown · query incomplete"
                : recent.Items.Count > 0 ? "Healthy signal · recent telemetry without errors" : "No recent telemetry";
            return new(summary, monitor.Snapshot, now, state, hours.Select(hour => new IncidentBucket(
                hour.ToString("HH:mm 'UTC'", System.Globalization.CultureInfo.InvariantCulture),
                exceptions.Items.Count(item => item.Timestamp >= hour && item.Timestamp < hour.AddHours(1)))).ToArray(),
                exceptions.NextCursor is not null);
        }
        catch (Exception error) when (error is TelemetryUnavailableException ||
            error is OperationCanceledException && !token.IsCancellationRequested)
        {
            return new(summary, monitor.Snapshot, now, "Telemetry unavailable", [], false);
        }
    }

    [HttpGet("{id:long}")]
    public Task<IncidentDetail> Get(long scopeId, long id, CancellationToken token) => incidents.GetAsync(scopeId, id, token);

    [HttpGet("{id:long}/timeline")]
    public Task<IncidentPage<IncidentEntry>> Timeline(long scopeId, long id, [FromQuery] long after, CancellationToken token) =>
        incidents.TimelineAsync(scopeId, id, after, token);

    [HttpGet("{id:long}/evidence")]
    public Task<IncidentPage<EvidenceItem>> Evidence(long scopeId, long id, [FromQuery] long after, CancellationToken token) =>
        incidents.EvidenceAsync(scopeId, id, after, token);

    [HttpGet("responders")]
    public Task<IReadOnlyList<RegistryUser>> Responders(long scopeId, CancellationToken token) => incidents.RespondersAsync(scopeId, token);

    [HttpGet("capabilities")]
    public Task<IncidentCapabilities> Capabilities(long scopeId, CancellationToken token) => incidents.CapabilitiesAsync(scopeId, token);

    [HttpPost]
    [ProducesResponseType<CreatedIncident>(201)]
    public async Task<IActionResult> Create(long scopeId, CreateIncident input, CancellationToken token)
    {
        var id = await incidents.CreateAsync(scopeId, input, token);
        return CreatedAtAction(nameof(Get), new { scopeId, id }, new CreatedIncident(id));
    }

    [HttpPost("{id:long}/{operation:regex(^(transition|assign|comment|note)$)}")]
    [ProducesResponseType(204)]
    public async Task<IActionResult> Change(long scopeId, long id, IncidentAction operation, IncidentChange input, CancellationToken token)
    {
        await incidents.ChangeAsync(scopeId, id, operation, input, token);
        return NoContent();
    }

    public sealed record CreatedIncident(long Id);
    public sealed record ScopeDashboard(IncidentDashboard Incidents, DetectionHealth Worker, DateTimeOffset AsOfUtc, string TelemetryState,
        IReadOnlyList<IncidentBucket> ExceptionTrend, bool ExceptionTrendPartial);
}

[ApiController]
[Route("api/detection/rules")]
[Authorize(Policy = RegistrySecurity.AdminPolicy)]
[AutoValidateAntiforgeryToken]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class DetectionRulesController(IOptions<DetectionSettings> settings, IDetectionStore store, ICurrentRegistryActor actor)
    : ControllerBase
{
    [HttpGet]
    public async Task<IReadOnlyList<RuleResponse>> List(CancellationToken token)
    {
        var rules = new List<RuleResponse>();
        foreach (var code in DetectionSettings.SeqRules)
        {
            var rule = settings.Value.For(code);
            rules.Add(new(code, rule, await store.RuleOverrideAsync(code, token) ?? rule.Enabled));
        }
        return rules;
    }

    [HttpPut("{rule}")]
    [ProducesResponseType(204)]
    public async Task<IActionResult> Set(RuleCode rule, RuleState input, CancellationToken token)
    {
        if (!DetectionSettings.SeqRules.Contains(rule)) return BadRequest();
        var current = await actor.GetAsync(token);
        if (current is not { IsAdmin: true }) return Forbid();
        await store.SetRuleOverrideAsync(rule, input.Enabled, current.UserId, token);
        return NoContent();
    }

    public sealed record RuleState(bool Enabled);
    public sealed record RuleResponse(RuleCode Code, RuleSettings Settings, bool Enabled);
}
