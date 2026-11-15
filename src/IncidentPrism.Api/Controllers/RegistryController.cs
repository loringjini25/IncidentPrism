using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using IncidentPrism.Api.Security;
using IncidentPrism.Application.Access;
using IncidentPrism.Application.Registry;

namespace IncidentPrism.Api.Controllers;

[ApiController]
[Route("api")]
[Authorize(Policy = RegistrySecurity.RegistryPolicy)]
[AutoValidateAntiforgeryToken]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class RegistryController(RegistryManagement registry) : ControllerBase
{
    [HttpGet("applications")]
    public async Task<IReadOnlyList<ApplicationSummary>> ListApplications(CancellationToken token) =>
        await registry.ListApplicationsAsync(token);

    [HttpGet("applications/{id:long}")]
    public async Task<ApplicationDetails> GetApplication(long id, CancellationToken token) =>
        await registry.GetApplicationAsync(id, token);

    [HttpPost("applications")]
    [ProducesResponseType<ApplicationSummary>(201)]
    [Authorize(Policy = RegistrySecurity.AdminPolicy)]
    public async Task<ActionResult<ApplicationSummary>> CreateApplication(CreateApplicationRequest request, CancellationToken token)
    {
        var application = await registry.CreateApplicationAsync(request.Slug, request.DisplayName, token);
        return CreatedAtAction(nameof(GetApplication), new { id = application.ApplicationId }, application);
    }

    [HttpPut("applications/{id:long}")]
    [ProducesResponseType(204)]
    [Authorize(Policy = RegistrySecurity.AdminPolicy)]
    public async Task<IActionResult> UpdateApplication(long id, RenameRequest request, CancellationToken token)
    {
        await registry.UpdateApplicationAsync(id, request.DisplayName, token);
        return NoContent();
    }

    [HttpPost("applications/{id:long}/archive")]
    [ProducesResponseType(204)]
    [Authorize(Policy = RegistrySecurity.AdminPolicy)]
    public async Task<IActionResult> ArchiveApplication(long id, CancellationToken token)
    {
        await registry.ArchiveApplicationAsync(id, token);
        return NoContent();
    }

    [HttpGet("environments")]
    public async Task<IReadOnlyList<EnvironmentSummary>> ListEnvironments(CancellationToken token) =>
        await registry.ListEnvironmentsAsync(token);

    [HttpPost("environments")]
    [ProducesResponseType<EnvironmentSummary>(201)]
    [Authorize(Policy = RegistrySecurity.AdminPolicy)]
    public async Task<ActionResult<EnvironmentSummary>> CreateEnvironment(CreateEnvironmentRequest request, CancellationToken token)
    {
        var environment = await registry.CreateEnvironmentAsync(request.Code, request.DisplayName, token);
        return Created("/api/environments", environment);
    }

    [HttpPut("environments/{id:long}")]
    [ProducesResponseType(204)]
    [Authorize(Policy = RegistrySecurity.AdminPolicy)]
    public async Task<IActionResult> UpdateEnvironment(long id, RenameRequest request, CancellationToken token)
    {
        await registry.UpdateEnvironmentAsync(id, request.DisplayName, token);
        return NoContent();
    }

    [HttpPost("applications/{id:long}/environments")]
    [ProducesResponseType<ScopeAssociation>(201)]
    [Authorize(Policy = RegistrySecurity.AdminPolicy)]
    public async Task<IActionResult> AssociateEnvironment(long id, AssociateRequest request, CancellationToken token)
    {
        var scopeId = await registry.AssociateAsync(id, request.EnvironmentId, token);
        return CreatedAtAction(nameof(GetApplication), new { id }, new ScopeAssociation(scopeId));
    }

    [HttpGet("access/users")]
    [Authorize(Policy = RegistrySecurity.AdminPolicy)]
    public async Task<IReadOnlyList<RegistryUser>> ListUsers(CancellationToken token) =>
        await registry.ListUsersAsync(token);

    [HttpGet("scopes/{scopeId:long}/grants")]
    [Authorize(Policy = RegistrySecurity.AdminPolicy)]
    public async Task<IReadOnlyList<ScopeGrant>> ListGrants(long scopeId, CancellationToken token) =>
        await registry.ListGrantsAsync(scopeId, token);

    [HttpPost("scopes/{scopeId:long}/grants")]
    [ProducesResponseType(204)]
    [Authorize(Policy = RegistrySecurity.AdminPolicy)]
    public async Task<IActionResult> Grant(long scopeId, GrantRequest request, CancellationToken token)
    {
        await registry.GrantAsync(scopeId, request.UserId, request.RoleId, token);
        return NoContent();
    }

    [HttpDelete("scopes/{scopeId:long}/grants/{userId:long}/{roleId:int}")]
    [ProducesResponseType(204)]
    [Authorize(Policy = RegistrySecurity.AdminPolicy)]
    public async Task<IActionResult> Revoke(long scopeId, long userId, int roleId, CancellationToken token)
    {
        await registry.RevokeAsync(scopeId, userId, roleId, token);
        return NoContent();
    }

    public sealed record CreateApplicationRequest(
        [Required, StringLength(64)] string Slug, [Required, StringLength(200)] string DisplayName);

    public sealed record CreateEnvironmentRequest(
        [Required, StringLength(64)] string Code, [Required, StringLength(200)] string DisplayName);

    public sealed record RenameRequest([Required, StringLength(200)] string DisplayName);
    public sealed record AssociateRequest([Range(typeof(long), "1", "9223372036854775807")] long EnvironmentId);
    public sealed record ScopeAssociation(long ApplicationEnvironmentId);
    public sealed record GrantRequest([Range(typeof(long), "1", "9223372036854775807")] long UserId, int RoleId);
}
