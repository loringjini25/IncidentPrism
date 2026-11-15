using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using IncidentPrism.Application.Access;
using IncidentPrism.Application.Analysis;
using IncidentPrism.Application.Incidents;
using IncidentPrism.Application.Knowledge;
using IncidentPrism.Infrastructure.Persistence;
using Xunit;
using static IncidentPrism.IntegrationTests.RegistrySecurityTests;

namespace IncidentPrism.IntegrationTests;

public sealed class KnowledgeWorkflowTests(ITestOutputHelper output)
{
    [Fact]
    public async Task AnonymousKnowledgeSearchIsUnauthorized()
    {
        using var factory = new WebApplicationFactory<Program>();
        using var client = CreateClient(factory);
        await ExpectAsync(client, HttpMethod.Get, "/api/scopes/1/knowledge/search?q=timeout", HttpStatusCode.Unauthorized, null,
            TestContext.Current.CancellationToken);
    }

    [Fact(Skip = "Set OPSPILOT_TEST_SQLSERVER for the isolated knowledge workflow.",
        SkipType = typeof(SqlServerRegistryTests), SkipUnless = nameof(SqlServerRegistryTests.SqlServerConfigured))]
    public async Task UpgradePublicationRankingAndAccessUseRealSqlServer()
    {
        var token = TestContext.Current.CancellationToken;
        await SqlServerRegistryTests.WithDisposableDatabaseAsync(async connection =>
        {
            using var factory = CreateFactory(connection);
            await using var services = factory.Services.CreateAsyncScope();
            var db = services.ServiceProvider.GetRequiredService<OpsPilotDbContext>();
            await db.GetService<IMigrator>().MigrateAsync("20261114093736_AiIncidentAnalysis", token);
            await db.Database.ExecuteSqlRawAsync("""
                INSERT dbo.Applications (Slug, DisplayName) VALUES ('knowledge-app', 'Knowledge');
                INSERT dbo.Environments (Code, DisplayName) VALUES ('dev', 'Development'), ('qa', 'Quality');
                INSERT dbo.ApplicationEnvironments (ApplicationId, EnvironmentId)
                SELECT ApplicationId, EnvironmentId FROM dbo.Applications CROSS JOIN dbo.Environments;
                """, token);
            var scopes = await db.ApplicationEnvironments.OrderBy(item => item.ApplicationEnvironmentId).ToListAsync(token);
            var scope = scopes[0].ApplicationEnvironmentId;
            var other = scopes[1].ApplicationEnvironmentId;
            var users = services.ServiceProvider.GetRequiredService<IRegistryIdentityStore>();
            await users.RegisterSignInAsync(new(Issuer, "admin"), "Admin", token);
            await users.RegisterSignInAsync(new(Issuer, "viewer"), "Viewer", token);
            var adminId = (await users.FindActorAsync(new(Issuer, "admin"), token))!.UserId;
            var viewerId = (await users.FindActorAsync(new(Issuer, "viewer"), token))!.UserId;
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT dbo.UserRoles (UserId, RoleId) VALUES ({adminId}, 1);
                INSERT dbo.ApplicationAccessGrants (UserId, ApplicationEnvironmentId, RoleId) VALUES ({viewerId}, {scope}, 2);
                """, token);
            var incidents = services.ServiceProvider.GetRequiredService<IIncidentStore>();
            var incident = await incidents.CreateAsync(scope, adminId, new("Previous incident", null, IncidentSeverity.High, null, null, null), [], token);
            var detail = await incidents.GetAsync(scope, incident, true, token);
            await incidents.ChangeAsync(scope, incident, adminId, IncidentAction.Transition,
                new(detail.Version, IncidentStatus.Resolved, Note: "Verified recovery."), Convert.FromBase64String(detail.Version), token);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT dbo.AiInvestigationRuns (IncidentId,RequesterId,IdempotencyKey,Status,Provider,Model,PromptVersion,
                    SchemaVersion,RequestedUtc,Attempts,ChargedTokens)
                VALUES ({incident},{adminId},NEWID(),0,'fixture','incident-fixture-v1',1,1,SYSUTCDATETIME(),0,0);
                """, token);
            var oldRun = await db.Database.SqlQueryRaw<long>("SELECT Id AS [Value] FROM dbo.AiInvestigationRuns").SingleAsync(token);
            await db.Database.MigrateAsync(token);
            var analysis = services.ServiceProvider.GetRequiredService<IAnalysisStore>();
            Assert.Equal(oldRun, (await analysis.GetAsync(scope, incident, oldRun, token))!.Id);

            using var admin = CreateClient(factory, "admin");
            using var viewer = CreateClient(factory, "viewer");
            await SetCsrfAsync(admin, token);
            await SetCsrfAsync(viewer, token);
            var path = $"/api/scopes/{scope}/knowledge";
            var input = new KnowledgeInput("SQL timeout recovery", KnowledgeType.Runbook, "runbooks/sql-timeout.md",
                "# Diagnostic steps\nSQL command timeout SqlException error 1222. Review database blocking.", AllowFixtureAnalysis: true);
            await ExpectAsync(viewer, HttpMethod.Post, path, HttpStatusCode.Forbidden, input, token);
            await ExpectAsync(admin, HttpMethod.Post, path, HttpStatusCode.Created, input, token);
            await ExpectAsync(admin, HttpMethod.Post, path, HttpStatusCode.Conflict, input, token);
            var row = Assert.Single((await ReadAsync(admin, path, token)).GetProperty("items").EnumerateArray());
            var doc = row.GetProperty("id").GetInt64();
            var document = $"{path}/{doc}";
            var draft = await ReadAsync(admin, document, token);
            var v1 = draft.GetProperty("selected").GetProperty("id").GetInt64();
            var stamp = draft.GetProperty("document").GetProperty("version").GetString()!;
            await ExpectAsync(viewer, HttpMethod.Get, document + "?version=" + v1, HttpStatusCode.NotFound, null, token);
            await ExpectAsync(viewer, HttpMethod.Get, $"/api/scopes/{other}/knowledge/{doc}", HttpStatusCode.NotFound, null, token);
            var watch = Stopwatch.StartNew();
            await ExpectAsync(admin, HttpMethod.Post, $"{document}/versions/{v1}/publish", HttpStatusCode.NoContent, new PublicationInput(stamp), token);
            var publishMs = watch.Elapsed.TotalMilliseconds;
            var search = path + "/search?q=SQL%20command%20timeout%201222";
            Assert.Single((await ReadAsync(viewer, search, token)).EnumerateArray());
            var published = await ReadAsync(admin, document, token);
            stamp = published.GetProperty("document").GetProperty("version").GetString()!;
            await ExpectAsync(admin, HttpMethod.Put, document + "/draft", HttpStatusCode.OK,
                new DraftEdit("# Updated steps\nSQL command timeout 1222. Verify lock wait metrics.", stamp), token);
            draft = await ReadAsync(admin, document, token);
            var v2 = draft.GetProperty("selected").GetProperty("id").GetInt64();
            stamp = draft.GetProperty("document").GetProperty("version").GetString()!;
            var publishing = $"{document}/versions/{v2}/publish";
            using var secondAdmin = CreateClient(factory, "admin");
            await SetCsrfAsync(secondAdmin, token);
            var publications = await Task.WhenAll(admin.PostAsJsonAsync(publishing, new PublicationInput(stamp), token),
                secondAdmin.PostAsJsonAsync(publishing, new PublicationInput(stamp), token));
            try
            {
                Assert.Equal(new[] { HttpStatusCode.NoContent, HttpStatusCode.Conflict },
                    publications.Select(response => response.StatusCode).Order().ToArray());
            }
            finally { foreach (var response in publications) response.Dispose(); }
            var hit = Assert.Single((await ReadAsync(viewer, search, token)).EnumerateArray());
            Assert.Equal(v2, hit.GetProperty("versionId").GetInt64());
            Assert.Contains("database blocking", (await ReadAsync(viewer, document + "?version=" + v1, token)).GetProperty("markdown").GetString());
            await ExpectAsync(admin, HttpMethod.Post, path, HttpStatusCode.Created, new KnowledgeInput("Prior verified resolution",
                KnowledgeType.HistoricalIncident, "incident-" + incident, "# Resolution\nReviewed historical recovery.", incident), token);

            var store = services.ServiceProvider.GetRequiredService<IKnowledgeStore>();
            watch.Restart();
            Assert.True(await store.ReindexAsync(adminId, scope, "hash-v2", true, token));
            var reindexMs = watch.Elapsed.TotalMilliseconds;
            Assert.Single(await store.SearchAsync(viewerId, scope, "SQL timeout 1222", null, 5, null, false, token));
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE dbo.ApplicationAccessGrants WHERE UserId={viewerId}", token);
            await ExpectAsync(viewer, HttpMethod.Get, search, HttpStatusCode.NotFound, null, token);
            await ExpectAsync(viewer, HttpMethod.Get, document + "?version=" + v1, HttpStatusCode.NotFound, null, token);
            var current = await ReadAsync(admin, document, token);
            stamp = current.GetProperty("document").GetProperty("version").GetString()!;
            await ExpectAsync(admin, HttpMethod.Post, $"{document}/versions/{v2}/retire", HttpStatusCode.NoContent, new PublicationInput(stamp), token);
            Assert.Empty((await ReadAsync(admin, search, token)).EnumerateArray());
            output.WriteLine($"One-section publication HTTP elapsed {publishMs:F1} ms; index generation and activation {reindexMs:F1} ms.");
        }, token);
    }
}
