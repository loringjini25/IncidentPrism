using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using IncidentPrism.Application.Access;
using IncidentPrism.Application.Analysis;
using IncidentPrism.Application.Incidents;
using IncidentPrism.Infrastructure.Persistence;
using Xunit;
using static IncidentPrism.IntegrationTests.RegistrySecurityTests;

namespace IncidentPrism.IntegrationTests;

public sealed class AnalysisWorkflowTests
{
    [Fact]
    public async Task AnonymousAnalysisRequestIsUnauthorized()
    {
        using var factory = new WebApplicationFactory<Program>();
        using var client = CreateClient(factory);
        await ExpectAsync(client, HttpMethod.Get, "/api/scopes/1/incidents/1/analysis", HttpStatusCode.Unauthorized, null,
            TestContext.Current.CancellationToken);
    }

    [Fact(Skip = "Set OPSPILOT_TEST_SQLSERVER to run the isolated analysis workflow.",
        SkipType = typeof(SqlServerRegistryTests), SkipUnless = nameof(SqlServerRegistryTests.SqlServerConfigured))]
    public async Task AnalysisQueueUpgradesAndEnforcesAccessIdempotencyAndRecovery()
    {
        var token = TestContext.Current.CancellationToken;
        await SqlServerRegistryTests.WithDisposableDatabaseAsync(async connection =>
        {
            using var registryFactory = CreateFactory(connection);
            var settings = new AnalysisSettings { Enabled = true, AllowViewerReports = true, MaxConcurrent = 1, DailyTokens = 9500 };
            using var factory = registryFactory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
            {
                services.AddSingleton(settings);
                var worker = services.Single(item => item.ServiceType == typeof(IHostedService) &&
                    item.ImplementationType?.Name == "AnalysisWorker");
                services.Remove(worker);
                services.AddSingleton<IAnalysisProvider, FixtureAnalysisProvider>();
            }));

            await using var first = factory.Services.CreateAsyncScope();
            await using var second = factory.Services.CreateAsyncScope();
            var db = first.ServiceProvider.GetRequiredService<OpsPilotDbContext>();
            var queue = first.ServiceProvider.GetRequiredService<IAnalysisStore>();
            var replica = second.ServiceProvider.GetRequiredService<IAnalysisStore>();
            await db.GetService<IMigrator>().MigrateAsync("20261113205853_IncidentLifecycleAndDetection", token);
            await db.Database.ExecuteSqlRawAsync("""
                INSERT dbo.Applications (Slug, DisplayName) VALUES ('legacy', 'Legacy application');
                INSERT dbo.Environments (Code, DisplayName) VALUES ('dev', 'Development'), ('qa', 'Quality');
                INSERT dbo.ApplicationEnvironments (ApplicationId, EnvironmentId)
                SELECT ApplicationId, EnvironmentId FROM dbo.Applications CROSS JOIN dbo.Environments;
                """, token);
            var scopes = await db.ApplicationEnvironments.OrderBy(item => item.ApplicationEnvironmentId).ToListAsync(token);
            var scopeId = scopes[0].ApplicationEnvironmentId;
            var other = scopes[1].ApplicationEnvironmentId;
            var identities = first.ServiceProvider.GetRequiredService<IRegistryIdentityStore>();
            await identities.RegisterSignInAsync(new(Issuer, "responder"), "Responder", token);
            await identities.RegisterSignInAsync(new(Issuer, "viewer"), "Viewer", token);
            var responder = (await identities.FindActorAsync(new(Issuer, "responder"), token))!.UserId;
            var viewer = (await identities.FindActorAsync(new(Issuer, "viewer"), token))!.UserId;
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT dbo.ApplicationAccessGrants (UserId, ApplicationEnvironmentId, RoleId)
                VALUES ({responder}, {scopeId}, 3), ({viewer}, {scopeId}, 2);
                """, token);
            var incidents = first.ServiceProvider.GetRequiredService<IIncidentStore>();
            var id = await incidents.CreateAsync(scopeId, responder, new("Legacy incident", null, IncidentSeverity.High, null, null, null), [], token);
            var anotherId = await incidents.CreateAsync(scopeId, responder, new("Another incident", null, IncidentSeverity.Low, null, null, null), [], token);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT dbo.IncidentEvidenceReferences (IncidentId, SourceScopeId, Provider, Signal, SourceId, ObservedUtc, Excerpt)
                VALUES ({id}, {other}, 'Seq', 'Log', 'event-1', SYSUTCDATETIME(), 'CROSS_SCOPE_SENTINEL');
                """, token);
            await db.Database.MigrateAsync(token);
            Assert.Equal("Legacy incident", (await incidents.GetAsync(scopeId, id, true, token)).Incident.Title);

            using var engineer = CreateClient(factory, "responder");
            using var reader = CreateClient(factory, "viewer");
            await SetCsrfAsync(engineer, token);
            await SetCsrfAsync(reader, token);
            var path = $"/api/scopes/{scopeId}/incidents/{id}/analysis";
            var key = new { idempotencyKey = Guid.NewGuid() };
            await ExpectAsync(reader, HttpMethod.Post, path, HttpStatusCode.Forbidden, key, token);
            await ExpectAsync(engineer, HttpMethod.Get, $"/api/scopes/{other}/incidents/{id}/analysis", HttpStatusCode.NotFound, null, token);
            await ExpectAsync(engineer, HttpMethod.Post, path, HttpStatusCode.Accepted, key, token);
            await ExpectAsync(engineer, HttpMethod.Post, path, HttpStatusCode.Accepted, key, token);
            var runs = (await ReadAsync(engineer, path, token)).GetProperty("runs");
            var run = Assert.Single(runs.EnumerateArray()).GetProperty("id").GetInt64();
            await ExpectAsync(reader, HttpMethod.Get, $"{path}/{run}", HttpStatusCode.NotFound, null, token);
            await ExpectAsync(engineer, HttpMethod.Get, $"/api/scopes/{scopeId}/incidents/{anotherId}/analysis/{run}", HttpStatusCode.NotFound, null, token);
            var claims = await Task.WhenAll(queue.ClaimAsync(settings, token), replica.ClaimAsync(settings, token));
            var abandoned = Assert.Single(claims.OfType<AnalysisLease>());
            await Expire(run);
            var reclaimed = (await replica.ClaimAsync(settings, token))!;
            Assert.NotEqual(abandoned.Owner, reclaimed.Owner);
            Assert.Equal("lease_lost", await queue.ReserveAsync(abandoned, settings, token));
            Assert.Null(await replica.ReserveAsync(reclaimed, settings, token));
            var evidence = second.ServiceProvider.GetRequiredService<AnalysisEvidence>();
            var packet = await evidence.CollectAsync(reclaimed, settings.InputTokens, token);
            Assert.Contains(packet.Citations, item => item.Kind == "Timeline");
            Assert.DoesNotContain(packet.Citations, item => item.Kind is "Log" or "Trace" || item.Text.Contains("CROSS_SCOPE_SENTINEL"));
            var reply = await new FixtureAnalysisProvider(settings).AnalyzeAsync(packet, token);
            var result = AnalysisOutput.Validate(reply.Json, packet);
            Assert.NotNull(result);
            await replica.FinishAsync(reclaimed, new(null, result, new(reply.Json, InputTokens: 30, OutputTokens: 12), 21), settings, token);
            await queue.FinishAsync(abandoned, new("stale_worker"), settings, token);
            var report = await ReadAsync(reader, $"{path}/{run}/report", token);
            Assert.Equal("insufficient_evidence", report.GetProperty("report").GetProperty("outcome").GetString());
            Assert.Equal(30, (await ReadAsync(reader, $"{path}/{run}", token)).GetProperty("inputTokens").GetInt32());
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT dbo.AiRunEvidence (RunId, SourceScopeId, CitationId, Kind, Text, ObservedUtc)
                VALUES ({run}, {other}, 'E99', 'Incident', 'CROSS_SCOPE_SENTINEL', SYSUTCDATETIME());
                """, token);
            await ExpectAsync(reader, HttpMethod.Get, $"{path}/{run}/report", HttpStatusCode.NotFound, null, token);
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM dbo.AiRunEvidence WHERE RunId = {run} AND CitationId = 'E99'", token);

            await ExpectAsync(engineer, HttpMethod.Post, path, HttpStatusCode.Accepted, new { idempotencyKey = Guid.NewGuid() }, token);
            var uncertain = (await queue.ClaimAsync(settings, token))!;
            Assert.Equal("budget_exhausted", await queue.ReserveAsync(uncertain, settings, token));
            var raisedBudget = new AnalysisSettings { DailyTokens = 20_000 };
            Assert.Null(await queue.ReserveAsync(uncertain, raisedBudget, token));
            await Expire(uncertain.Id);
            Assert.Null(await replica.ClaimAsync(settings, token));
            Assert.Equal("provider_outcome_unknown", (await queue.GetAsync(scopeId, id, uncertain.Id, token))!.Failure);

            await ExpectAsync(engineer, HttpMethod.Post, path, HttpStatusCode.Accepted, new { idempotencyKey = Guid.NewGuid() }, token);
            var latest = (await queue.ListAsync(scopeId, id, false, 0, token))[0];
            await ExpectAsync(engineer, HttpMethod.Post, $"{path}/{latest.Id}/cancel", HttpStatusCode.NoContent, null, token);
            Assert.Equal(AnalysisStatus.Cancelled, (await queue.GetAsync(scopeId, id, latest.Id, token))!.Status);

            await ExpectAsync(engineer, HttpMethod.Post, path, HttpStatusCode.Accepted, new { idempotencyKey = Guid.NewGuid() }, token);
            var revoked = (await queue.ClaimAsync(settings, token))!;
            await ExpectAsync(engineer, HttpMethod.Post, path, HttpStatusCode.TooManyRequests, new { idempotencyKey = Guid.NewGuid() }, token);
            await db.Database.ExecuteSqlRawAsync("DELETE FROM dbo.ApplicationAccessGrants", token);
            Assert.Equal("access_revoked", await queue.ReserveAsync(revoked, settings, token));
            await ExpectAsync(reader, HttpMethod.Get, $"{path}/{run}/report", HttpStatusCode.NotFound, null, token);
            await ExpectAsync(engineer, HttpMethod.Get, $"{path}/{run}/citations", HttpStatusCode.NotFound, null, token);

            async Task Expire(long runId) => await db.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE dbo.AiInvestigationRuns SET LeaseUntilUtc = DATEADD(second,-1,SYSUTCDATETIME()) WHERE Id={runId}", token);
        }, token);
    }
}
