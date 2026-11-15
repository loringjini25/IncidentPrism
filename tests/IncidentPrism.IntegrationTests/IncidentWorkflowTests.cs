using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using IncidentPrism.Application.Access;
using IncidentPrism.Application.Incidents;
using IncidentPrism.Application.Telemetry;
using IncidentPrism.Infrastructure.Persistence;
using Xunit;
using static IncidentPrism.IntegrationTests.RegistrySecurityTests;

namespace IncidentPrism.IntegrationTests;

public sealed class IncidentWorkflowTests
{
    [Fact]
    public async Task AnonymousIncidentRequestIsUnauthorized()
    {
        using var factory = new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program>();
        using var client = CreateClient(factory);
        await ExpectAsync(client, HttpMethod.Get, "/api/scopes/1/incidents", HttpStatusCode.Unauthorized, null,
            TestContext.Current.CancellationToken);
    }

    [Fact(Skip = "Set OPSPILOT_TEST_SQLSERVER to run the isolated incident workflow.",
        SkipType = typeof(SqlServerRegistryTests), SkipUnless = nameof(SqlServerRegistryTests.SqlServerConfigured))]
    public async Task IncidentWorkflowPersistsAuditAndFencesExpiredLeases()
    {
        var token = TestContext.Current.CancellationToken;
        await SqlServerRegistryTests.WithDisposableDatabaseAsync(async connection =>
        {
            using var factory = CreateFactory(connection);
            long scopeId;
            long secondScope;
            long responder;
            long viewer;
            long service;
            await using (var services = factory.Services.CreateAsyncScope())
            {
                var db = services.ServiceProvider.GetRequiredService<OpsPilotDbContext>();
                await db.GetService<IMigrator>().MigrateAsync("20261113182307_MonitoredServiceRegistry", token);
                await db.Database.ExecuteSqlRawAsync("""
                    INSERT dbo.Applications (Slug, DisplayName) VALUES ('existing-app', 'Existing');
                    INSERT dbo.Environments (Code, DisplayName) VALUES ('dev', 'Development'), ('qa', 'Quality');
                    INSERT dbo.ApplicationEnvironments (ApplicationId, EnvironmentId)
                    SELECT ApplicationId, EnvironmentId FROM dbo.Applications CROSS JOIN dbo.Environments;
                    """, token);
                await db.Database.MigrateAsync(token);
                Assert.True(await db.Applications.AnyAsync(item => item.Slug == "existing-app", token));
                var scopes = await db.ApplicationEnvironments.OrderBy(item => item.ApplicationEnvironmentId).ToListAsync(token);
                scopeId = scopes[0].ApplicationEnvironmentId;
                secondScope = scopes[1].ApplicationEnvironmentId;
                var identities = services.ServiceProvider.GetRequiredService<IRegistryIdentityStore>();
                foreach (var subject in new[] { "admin", "responder", "viewer" })
                    await identities.RegisterSignInAsync(new(Issuer, subject), subject, token);
                var admin = (await identities.FindActorAsync(new(Issuer, "admin"), token))!.UserId;
                responder = (await identities.FindActorAsync(new(Issuer, "responder"), token))!.UserId;
                viewer = (await identities.FindActorAsync(new(Issuer, "viewer"), token))!.UserId;
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT dbo.UserRoles (UserId, RoleId) VALUES ({admin}, 1);
                    INSERT dbo.ApplicationAccessGrants (UserId, ApplicationEnvironmentId, RoleId)
                    VALUES ({responder}, {scopeId}, 3), ({viewer}, {scopeId}, 2);
                    """, token);
                var registry = services.ServiceProvider.GetRequiredService<IServiceRegistry>();
                service = (await registry.CreateAsync(admin, scopeId, "sample", "downstream", token)).Service.ServiceRegistrationId;
            }

            using var adminClient = CreateClient(factory, "admin");
            using var reader = CreateClient(factory, "viewer");
            using var engineer = CreateClient(factory, "responder");
            await SetCsrfAsync(adminClient, token);
            await SetCsrfAsync(reader, token);
            await SetCsrfAsync(engineer, token);
            var root = $"/api/scopes/{scopeId}/incidents";
            await ExpectAsync(reader, HttpMethod.Get, $"/api/scopes/{secondScope}/incidents", HttpStatusCode.NotFound, null, token);
            await ExpectAsync(reader, HttpMethod.Post, root, HttpStatusCode.Forbidden, new { title = "Blocked", severity = 1 }, token);
            await ExpectAsync(engineer, HttpMethod.Post, root, HttpStatusCode.Created, new { title = "Manual", severity = 1, serviceId = service }, token);
            var list = await ReadAsync(reader, root + "?origin=Manual", token);
            var id = list.GetProperty("items")[0].GetProperty("id").GetInt64();
            var incident = root + "/" + id;
            async Task<string> Version() => (await ReadAsync(engineer, incident, token)).GetProperty("version").GetString()!;
            var version = await Version();
            await ExpectAsync(engineer, HttpMethod.Post, incident + "/transition", HttpStatusCode.Conflict, new { version, status = 2 }, token);
            await ExpectAsync(engineer, HttpMethod.Post, incident + "/transition", HttpStatusCode.NoContent, new { version, status = 1 }, token);
            await ExpectAsync(engineer, HttpMethod.Post, incident + "/note", HttpStatusCode.Conflict, new { version, note = "Stale" }, token);
            version = await Version();
            await ExpectAsync(engineer, HttpMethod.Post, incident + "/assign", HttpStatusCode.BadRequest, new { version, assignedUserId = viewer }, token);
            await ExpectAsync(engineer, HttpMethod.Post, incident + "/assign", HttpStatusCode.NoContent, new { version, assignedUserId = responder }, token);
            version = await Version();
            await ExpectAsync(engineer, HttpMethod.Post, incident + "/note", HttpStatusCode.NoContent, new { version, note = "Investigate" }, token);
            version = await Version();
            await ExpectAsync(engineer, HttpMethod.Post, incident + "/transition", HttpStatusCode.BadRequest, new { version, status = 3 }, token);
            await ExpectAsync(engineer, HttpMethod.Post, incident + "/transition", HttpStatusCode.NoContent, new { version, status = 3, note = "Resolved" }, token);
            Assert.Equal(5, (await ReadAsync(reader, incident + "/timeline", token)).GetProperty("items").GetArrayLength());
            await ExpectAsync(adminClient, HttpMethod.Delete, $"/api/scopes/{scopeId}/grants/{viewer}/2", HttpStatusCode.NoContent, null, token);
            await ExpectAsync(reader, HttpMethod.Get, incident + "/evidence", HttpStatusCode.NotFound, null, token);

            await using var first = factory.Services.CreateAsyncScope();
            await using var second = factory.Services.CreateAsyncScope();
            var detector = first.ServiceProvider.GetRequiredService<IDetectionStore>();
            var competitor = second.ServiceProvider.GetRequiredService<IDetectionStore>();
            var database = first.ServiceProvider.GetRequiredService<OpsPilotDbContext>();
            var lease = (await detector.AcquireAsync(scopeId, RuleCode.Http500, 1, "first", TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(3), token))!;
            Assert.Null(await competitor.AcquireAsync(scopeId, RuleCode.Http500, 1, "second", TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(3), token));
            await database.Database.ExecuteSqlRawAsync("UPDATE dbo.DetectionProgress SET LeaseUntilUtc = DATEADD(second,-1,SYSUTCDATETIME())", token);
            var reclaimed = (await competitor.AcquireAsync(scopeId, RuleCode.Http500, 1, "second", TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(3), token))!;
            Assert.True(reclaimed.Fence > lease.Fence);
            var to = lease.Watermark.AddMinutes(2);
            var evidence = Enumerable.Range(1, 2).Select(index => IncidentRules.Classify(scopeId, RuleCode.Http500,
                new TelemetryEvent($"event-{index:x}", lease.Watermark.AddSeconds(index), null, service, "downstream", "Error",
                    "Application log", index.ToString("x32"), index.ToString("x16"), null,
                    new Dictionary<string, string> { ["opspilot.failure"] = "http-500", ["http.response.status_code"] = "500" }))!).ToArray();
            var rule = new RuleSettings(Threshold: 2);
            Assert.Null(await detector.CommitAsync(lease, rule, lease.Watermark, to, evidence, token));
            Assert.Equal(1, (await competitor.CommitAsync(reclaimed, rule, lease.Watermark, to, evidence, token))?.Created);
            var replay = (await detector.AcquireAsync(scopeId, RuleCode.Http500, 1, "restart", TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(3), token))!;
            Assert.Equal(to, replay.Watermark);
            Assert.Equal(2, (await detector.CommitAsync(replay, rule, lease.Watermark, to.AddMinutes(1), evidence, token))?.Deduplicated);
            var automatic = (await ReadAsync(adminClient, root + "?origin=Automatic", token)).GetProperty("items");
            Assert.Equal(1, automatic.GetArrayLength());
            var detected = root + "/" + automatic[0].GetProperty("id").GetInt64();
            var dashboard = await ReadAsync(engineer, root + "/dashboard", token);
            Assert.Equal("downstream", dashboard.GetProperty("incidents").GetProperty("services")[0].GetProperty("label").GetString());
            Assert.Equal(2, (await ReadAsync(engineer, detected + "/evidence", token)).GetProperty("items").GetArrayLength());
            var audited = await database.Database.SqlQueryRaw<int>("SELECT COUNT(*) AS [Value] FROM dbo.AuditRecords WHERE ResourceType = 'Incident'").SingleAsync(token);
            Assert.Equal(6, audited);

            await ExpectAsync(engineer, HttpMethod.Get, "/api/detection/rules", HttpStatusCode.Forbidden, null, token);
            await ExpectAsync(adminClient, HttpMethod.Put, "/api/detection/rules/1", HttpStatusCode.NoContent, new { enabled = false }, token);
            Assert.Null(await detector.AcquireAsync(scopeId, RuleCode.Http500, 1, "disabled", TimeSpan.FromMinutes(1), TimeSpan.Zero, token));
            await ExpectAsync(adminClient, HttpMethod.Put, "/api/detection/rules/1", HttpStatusCode.NoContent, new { enabled = true }, token);

            var contenders = await Task.WhenAll(
                detector.AcquireAsync(scopeId, RuleCode.Http500, 1, "replica-a", TimeSpan.FromMinutes(1), TimeSpan.Zero, token),
                competitor.AcquireAsync(scopeId, RuleCode.Http500, 1, "replica-b", TimeSpan.FromMinutes(1), TimeSpan.Zero, token));
            var winner = Assert.Single(contenders.OfType<DetectionLease>());
            var owner = contenders[0] is null ? competitor : detector;
            await owner.ReleaseAsync(winner, token);
        }, token);
    }
}
