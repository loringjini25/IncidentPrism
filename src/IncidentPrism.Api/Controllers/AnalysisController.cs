using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using IncidentPrism.Api.Security;
using IncidentPrism.Application.Analysis;

namespace IncidentPrism.Api.Controllers;

[ApiController]
[Route("api/scopes/{scopeId:long}/incidents/{incidentId:long}/analysis")]
[Authorize(Policy = RegistrySecurity.RegistryPolicy)]
[AutoValidateAntiforgeryToken]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class AnalysisController(AnalysisManagement analysis) : ControllerBase
{
    [HttpGet]
    public Task<AnalysisView> List(long scopeId, long incidentId, [FromQuery] long before, [FromQuery] bool investigation,
        CancellationToken token) => analysis.ListAsync(scopeId, incidentId, before, token, investigation);

    [HttpPost]
    [ProducesResponseType<AnalysisRun>(202)]
    public async Task<IActionResult> RequestAnalysis(long scopeId, long incidentId, RequestInput input, CancellationToken token)
    {
        var run = await analysis.RequestAsync(scopeId, incidentId, input.IdempotencyKey, token, input.Investigation, input.Question);
        return AcceptedAtAction(nameof(Get), new { scopeId, incidentId, runId = run.Id }, run);
    }

    [HttpGet("{runId:long}")]
    public Task<AnalysisRun> Get(long scopeId, long incidentId, long runId, CancellationToken token) =>
        analysis.GetAsync(scopeId, incidentId, runId, token);

    [HttpGet("{runId:long}/report")]
    public Task<AnalysisResult> Report(long scopeId, long incidentId, long runId, CancellationToken token) =>
        analysis.ResultAsync(scopeId, incidentId, runId, token);

    [HttpGet("{runId:long}/citations")]
    public async Task<IReadOnlyList<AnalysisCitation>> Citations(long scopeId, long incidentId, long runId, CancellationToken token) =>
        (await analysis.ResultAsync(scopeId, incidentId, runId, token)).Citations;

    [HttpPost("{runId:long}/cancel")]
    [ProducesResponseType(204)]
    public async Task<IActionResult> Cancel(long scopeId, long incidentId, long runId, CancellationToken token)
    {
        await analysis.CancelAsync(scopeId, incidentId, runId, token);
        return NoContent();
    }

    [HttpGet("{runId:long}/tools")]
    public Task<IReadOnlyList<ToolActivity>> Tools(long scopeId, long incidentId, long runId, CancellationToken token) =>
        analysis.ActivityAsync(scopeId, incidentId, runId, token);

    public sealed record RequestInput(Guid IdempotencyKey, bool Investigation = false, string? Question = null);
}
