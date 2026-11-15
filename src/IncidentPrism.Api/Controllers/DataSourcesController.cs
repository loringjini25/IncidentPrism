using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using IncidentPrism.Api.Security;
using IncidentPrism.Application.Access;
using IncidentPrism.Application.Registry;
using IncidentPrism.Application.Telemetry;

namespace IncidentPrism.Api.Controllers;

[ApiController]
[Route("api/data-sources")]
[Authorize(Policy = RegistrySecurity.AdminPolicy)]
[AutoValidateAntiforgeryToken]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class DataSourcesController(ICurrentRegistryActor current, ISqlLogProfiles profiles, ISqlLogStore sources)
    : ControllerBase
{
    [HttpGet]
    public async Task<IReadOnlyList<SqlLogSourceView>> List(long after, CancellationToken token) =>
        await sources.ListForAdminAsync(Math.Max(after, 0),
            await current.GetAsync(token) ?? throw new RegistryException(RegistryFailure.Forbidden, "Administrator access is required."), token);

    [HttpGet("profiles")]
    public IReadOnlyList<SqlLogProfile> Profiles() => profiles.Profiles();

    [HttpPost("profiles/{profile}/test")]
    [ProducesResponseType(204)]
    public async Task<IActionResult> Test(string profile, ConnectionTest input, CancellationToken token)
    {
        await profiles.TestAsync(profile, input.Database, token);
        return NoContent();
    }

    [HttpGet("profiles/{profile}/databases")]
    public Task<IReadOnlyList<string>> Databases(string profile, CancellationToken token) => profiles.DatabasesAsync(profile, token);

    [HttpGet("profiles/{profile}/tables")]
    public Task<IReadOnlyList<SqlLogTable>> Tables(string profile, string database, string? search, CancellationToken token) =>
        profiles.TablesAsync(profile, database, search, token);

    [HttpPost("columns")]
    public Task<IReadOnlyList<SqlLogColumn>> Columns(SqlLogTarget target, CancellationToken token) =>
        profiles.ColumnsAsync(target, token);

    [HttpPost("preview")]
    public Task<SqlLogPreview> Preview(SqlLogMapping mapping, CancellationToken token) => profiles.PreviewAsync(mapping, token);

    public sealed record ConnectionTest(string Database);
}
