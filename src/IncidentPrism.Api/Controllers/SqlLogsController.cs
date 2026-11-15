using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using IncidentPrism.Api.Security;
using IncidentPrism.Application.Access;
using IncidentPrism.Application.Registry;
using IncidentPrism.Application.Telemetry;

namespace IncidentPrism.Api.Controllers;

[ApiController]
[Route("api/scopes/{scopeId:long}/sql-logs")]
[Authorize(Policy = RegistrySecurity.RegistryPolicy)]
[AutoValidateAntiforgeryToken]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class SqlLogsController(ICurrentRegistryActor current, IServiceRegistry services, ISqlLogStore sources,
    ISqlLogProfiles profiles) : ControllerBase
{
    [HttpGet]
    public async Task<IReadOnlyList<SqlLogSourceView>> List(long scopeId, CancellationToken token)
    {
        await RequireScopeAsync(scopeId, token);
        return (await sources.ListAsync(scopeId, token)).Select(Published).ToArray();
    }

    [HttpPost]
    [ProducesResponseType<SqlLogSourceView>(201)]
    [Authorize(Policy = RegistrySecurity.AdminPolicy)]
    public async Task<IActionResult> Register(long scopeId, SqlLogRegistration input, CancellationToken token)
    {
        var actor = await RequireScopeAsync(scopeId, token);
        if (input.Mapping is { } mapping)
        {
            input = input with { Mapping = (await profiles.PreviewAsync(mapping, token)).Mapping };
            if (input.Settings.Validate() is null)
                throw new TelemetryValidationException("Confirm the SQL source time zone before saving.");
        }
        else if (!(await profiles.OpenAsync(null, token)).Configured)
            throw new SqlLogUnavailableException("Source connection unconfigured");
        var source = await sources.RegisterAsync(scopeId, input, actor, token);
        return CreatedAtAction(nameof(Dashboard), new { scopeId, sourceId = source.Id }, source);
    }

    [HttpPut("{sourceId:long}")]
    [Authorize(Policy = RegistrySecurity.AdminPolicy)]
    public async Task<SqlLogSourceView> Configure(long scopeId, long sourceId, SqlLogConfiguration input, CancellationToken token)
    {
        var actor = await RequireScopeAsync(scopeId, token);
        var source = await sources.FindAsync(scopeId, sourceId, token) ?? throw Missing();
        if (input.Enabled && source.Mapping is { } mapping)
        {
            await profiles.OpenAsync(mapping, token);
            if (input.Validate() is null)
                throw new TelemetryValidationException("Confirm the SQL source time zone before enabling monitoring.");
        }
        return await sources.ConfigureAsync(scopeId, sourceId, input, actor, token);
    }

    [HttpGet("{sourceId:long}")]
    public async Task<SqlLogDashboard> Dashboard(long scopeId, long sourceId, CancellationToken token)
    {
        var source = await RequireSourceAsync(scopeId, sourceId, token);
        var reader = await profiles.OpenAsync(source.Mapping, token);
        var totals = await reader.TotalsAsync(token);
        var recent = await reader.SearchAsync(new(Limit: 5), token);
        await RequireScopeAsync(scopeId, token);
        return new(Published(source), totals, recent.Items);
    }

    [HttpGet("{sourceId:long}/logs")]
    public async Task<SqlLogPage> Search(long scopeId, long sourceId, [FromQuery] SqlLogQuery query, CancellationToken token)
    {
        var source = await RequireSourceAsync(scopeId, sourceId, token);
        var reader = await profiles.OpenAsync(source.Mapping, token);
        var page = await reader.SearchAsync(query, token);
        await RequireScopeAsync(scopeId, token);
        return page;
    }

    [HttpGet("{sourceId:long}/logs/{logId:int}")]
    public async Task<SqlLogRow> Read(long scopeId, long sourceId, int logId, CancellationToken token)
    {
        var source = await RequireSourceAsync(scopeId, sourceId, token);
        var reader = await profiles.OpenAsync(source.Mapping, token);
        var row = logId > 0 ? await reader.GetAsync(logId, token) : null;
        await RequireScopeAsync(scopeId, token);
        return row ?? throw Missing();
    }

    [HttpPost("{sourceId:long}/backfill")]
    [Authorize(Policy = RegistrySecurity.AdminPolicy)]
    public async Task<SqlLogBackfillResult> Backfill(long scopeId, long sourceId, SqlLogBackfill input, CancellationToken token)
    {
        var source = await RequireSourceAsync(scopeId, sourceId, token);
        if (input.FromId <= 0 || input.ToId < input.FromId || input.ToId - input.FromId >= 500)
            throw new TelemetryValidationException("Choose an inclusive span of up to 500 positive log identifiers.");
        var reader = await profiles.OpenAsync(source.Mapping, token);
        var rows = await reader.BatchAsync(input.FromId - 1, input.ToId, 500, token);
        return await sources.BackfillAsync(scopeId, sourceId, rows, input.Import, await RequireScopeAsync(scopeId, token), token);
    }

    private async Task<SqlLogSourceView> RequireSourceAsync(long scope, long source, CancellationToken token)
    {
        await RequireScopeAsync(scope, token);
        return await sources.FindAsync(scope, source, token) ?? throw Missing();
    }

    private async Task<RegistryActor> RequireScopeAsync(long scope, CancellationToken token)
    {
        var actor = await current.GetAsync(token);
        if (actor is null || !await services.CanReadScopeAsync(actor, scope, token)) throw Missing();
        return actor;
    }

    private static RegistryException Missing() => new(RegistryFailure.NotFound, "SQL log source or record not found.");
    private static SqlLogSourceView Published(SqlLogSourceView source) => source with { Mapping = null, InitialLogId = null };
}
