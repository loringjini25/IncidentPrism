using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using OpsPilot.Api.Security;
using OpsPilot.Application.Knowledge;

namespace OpsPilot.Api.Controllers;

[ApiController]
[Route("api/scopes/{scopeId:long}/knowledge")]
[Authorize(Policy = RegistrySecurity.RegistryPolicy)]
[AutoValidateAntiforgeryToken]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class KnowledgeController(KnowledgeManagement access, IKnowledgeStore store) : ControllerBase
{
    [HttpGet]
    public async Task<KnowledgeList> List(long scopeId, [FromQuery] KnowledgeFilter filter, CancellationToken token) =>
        await store.ListAsync(await access.UserAsync(scopeId, false, token), scopeId, filter, token);

    [HttpGet("{documentId:long}")]
    public async Task<KnowledgeDetail> Read(long scopeId, long documentId, [FromQuery] long? version, CancellationToken token) =>
        await store.ReadAsync(await access.UserAsync(scopeId, false, token), scopeId, documentId, version, token)
            ?? throw KnowledgeManagement.Missing();

    [HttpGet("search")]
    public async Task<IReadOnlyList<KnowledgeHit>> Search(long scopeId, [FromQuery] string q, [FromQuery] KnowledgeType? type,
        CancellationToken token, [FromQuery] int limit = 5) =>
        await store.SearchAsync(await access.UserAsync(scopeId, false, token), scopeId, q, type, limit, null, false, token);

    [HttpPost]
    [RequestSizeLimit(300_000)]
    public async Task<IActionResult> Create(long scopeId, KnowledgeInput input, CancellationToken token)
    {
        var id = await store.CreateAsync(await access.UserAsync(scopeId, true, token), scopeId, input, token);
        return CreatedAtAction(nameof(Read), new { scopeId, documentId = id }, new { id });
    }

    [HttpPut("{documentId:long}/draft")]
    [RequestSizeLimit(300_000)]
    public async Task<object> Draft(long scopeId, long documentId, DraftEdit input, CancellationToken token) =>
        new { id = await store.DraftAsync(await access.UserAsync(scopeId, true, token), scopeId, documentId, input, token) };

    [HttpPost("{documentId:long}/versions/{versionId:long}/publish")]
    public async Task<IActionResult> Publish(long scopeId, long documentId, long versionId, PublicationInput input, CancellationToken token)
    {
        await store.PublishAsync(await access.UserAsync(scopeId, true, token), scopeId, documentId, versionId, input.Version, token);
        return NoContent();
    }

    [HttpPost("{documentId:long}/versions/{versionId:long}/retire")]
    public async Task<IActionResult> Retire(long scopeId, long documentId, long versionId, PublicationInput input, CancellationToken token)
    {
        await store.RetireAsync(await access.UserAsync(scopeId, true, token), scopeId, documentId, versionId, input.Version, token);
        return NoContent();
    }

    [HttpPost("index")]
    public async Task<object> Index(long scopeId, IndexRequest input, CancellationToken token) =>
        new { ready = await store.ReindexAsync(await access.UserAsync(scopeId, true, token), scopeId, input.Model, input.Activate, token) };

    public sealed record IndexRequest(string Model, bool Activate);
}
