using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using IncidentPrism.Application.Access;
using IncidentPrism.Application.Analysis;
using IncidentPrism.Application.Incidents;
using IncidentPrism.Application.Telemetry;
using IncidentPrism.Infrastructure.Persistence;
using Xunit;
using static IncidentPrism.IntegrationTests.RegistrySecurityTests;

namespace IncidentPrism.IntegrationTests;

public sealed class InvestigationWorkflowTests
{
    [Fact(Skip = "Set OPSPILOT_TEST_SQLSERVER to verify durable investigation execution.",
        SkipType = typeof(SqlServerRegistryTests), SkipUnless = nameof(SqlServerRegistryTests.SqlServerConfigured))]
    public async Task WorkflowEnforcesLimitsRevocationAuditAndRecoveryOnSql()
    {
        var token = TestContext.Current.CancellationToken;
        await SqlServerRegistryTests.WithDisposableDatabaseAsync(async connection =>
        {
            using var factory = CreateFactory(connection);
            await using var scope = factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<OpsPilotDbContext>();
            await db.GetService<IMigrator>().MigrateAsync("20261114101628_KnowledgeBase", token);
            await db.Database.ExecuteSqlRawAsync("""
                INSERT dbo.Applications (Slug, DisplayName) VALUES ('agent', 'Agent');
                INSERT dbo.Environments (Code, DisplayName) VALUES ('dev', 'Development');
                INSERT dbo.ApplicationEnvironments (ApplicationId, EnvironmentId)
                SELECT ApplicationId, EnvironmentId FROM dbo.Applications CROSS JOIN dbo.Environments;
                """, token);
            var id = await db.ApplicationEnvironments.Select(item => item.ApplicationEnvironmentId).SingleAsync(token);
            var users = scope.ServiceProvider.GetRequiredService<IRegistryIdentityStore>();
            await users.RegisterSignInAsync(new(Issuer, "responder"), "Responder", token);
            var user = (await users.FindActorAsync(new(Issuer, "responder"), token))!.UserId;
            await Grant();
            var incidents = scope.ServiceProvider.GetRequiredService<IIncidentStore>();
            var incident = await incidents.CreateAsync(id, user, new("Legacy", null, IncidentSeverity.High, null, null, null), [], token);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT dbo.AiInvestigationRuns (IncidentId,RequesterId,IdempotencyKey,Status,Provider,Model,PromptVersion,
                    SchemaVersion,RequestedUtc,Attempts,ChargedTokens,FinishedUtc)
                VALUES ({incident},{user},NEWID(),4,'fixture','incident-fixture-v1',1,1,SYSUTCDATETIME(),0,0,SYSUTCDATETIME());
                """, token);
            await db.Database.MigrateAsync(token);
            var queue = scope.ServiceProvider.GetRequiredService<IAnalysisStore>();
            var store = scope.ServiceProvider.GetRequiredService<IInvestigationStore>();
            var diagnostics = scope.ServiceProvider.GetRequiredService<InvestigationDiagnostics>();
            Assert.Equal("Legacy", (await incidents.GetAsync(id, incident, true, token)).Incident.Title);
            Assert.False(Assert.Single(await queue.ListAsync(id, incident, false, 0, token)).Investigation);
            using var web = CreateClient(factory, "responder");
            await SetCsrfAsync(web, token);
            var path = $"/api/scopes/{id}/incidents/{incident}/analysis";
            var settings = new AnalysisSettings { RequestsPerUserPerHour = 20 };
            var now = DateTimeOffset.UtcNow;
            var baseline = new AnalysisPacket(incident, now.AddMinutes(-1), now, false, [new("E1", "Incident", now, "An incident is open.")]);

            var first = await Claim(settings);
            var invalid = await new InvestigationWorkflow(new TestProvider(_ => new("failure_statistics", "{\"scope\":999}")),
                store, diagnostics, settings, TimeProvider.System).ExecuteAsync(first, baseline, token);
            Assert.Equal("invalid_tool_arguments", invalid.Failure);
            Assert.Equal("denied", Assert.Single(await store.ActivityAsync(first.Id, token)).Status);
            await queue.FinishAsync(first, invalid, settings, token);

            var second = await Claim(settings);
            var repeat = await new InvestigationWorkflow(new TestProvider(_ => new("failure_statistics", "{\"minutes\":10}")),
                store, diagnostics, settings, TimeProvider.System).ExecuteAsync(second, baseline, token);
            Assert.Equal("duplicate_tool_request", repeat.Failure);
            Assert.Equal(2, (await store.ActivityAsync(second.Id, token)).Count);
            await queue.FinishAsync(second, repeat, settings, token);

            var capped = await Claim(settings);
            var cap = await new InvestigationWorkflow(new TestProvider(count => new("failure_statistics", "{\"minutes\":" + (count + 1) + "}")),
                store, diagnostics, settings, TimeProvider.System).ExecuteAsync(capped, baseline, token);
            Assert.Equal("investigation_budget_exhausted", cap.Failure);
            Assert.Equal(6, (await store.ActivityAsync(capped.Id, token)).Count);
            await queue.FinishAsync(capped, cap, settings, token);
            Assert.Equal(7, (await queue.GetAsync(id, incident, capped.Id, token))!.ProviderRequests);

            var denied = await Claim(settings);
            var deny = await new InvestigationWorkflow(new TestProvider(_ => new("incident_trace", "{\"reference\":1}")),
                store, diagnostics, settings, TimeProvider.System).ExecuteAsync(denied, baseline, token);
            Assert.Equal("resource_denied", deny.Failure);
            await queue.FinishAsync(denied, deny, settings, token);

            var revoked = await Claim(settings);
            var revoker = new TestProvider(_ => new("failure_statistics", "{\"minutes\":10}"), async () =>
                await db.Database.ExecuteSqlInterpolatedAsync($"DELETE dbo.ApplicationAccessGrants WHERE UserId={user}", token));
            var revocation = await new InvestigationWorkflow(revoker, store, diagnostics, settings, TimeProvider.System)
                .ExecuteAsync(revoked, baseline, token);
            Assert.Equal("access_revoked", revocation.Failure);
            Assert.Equal("denied", Assert.Single(await store.ActivityAsync(revoked.Id, token)).Status);
            await queue.FinishAsync(revoked, revocation, settings, token);
            await ExpectAsync(web, HttpMethod.Get, $"{path}/{revoked.Id}/tools", HttpStatusCode.NotFound, null, token);
            await Grant();

            var interrupted = await Claim(settings);
            Assert.True(await store.ProviderRequestAsync(interrupted, 7, token));
            var running = await store.BeginAsync(interrupted, InvestigationTools.Stats, "minutes=10", 6, token);
            Assert.NotNull(running);
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE dbo.AiInvestigationRuns SET LeaseUntilUtc=DATEADD(second,-1,SYSUTCDATETIME()) WHERE Id={interrupted.Id}", token);
            await using var restarted = factory.Services.CreateAsyncScope();
            Assert.Null(await restarted.ServiceProvider.GetRequiredService<IAnalysisStore>().ClaimAsync(settings, token));
            Assert.False(await store.EndAsync(interrupted, running.Value, "succeeded", 1, token));
            Assert.Equal("worker_interrupted", Assert.Single(await store.ActivityAsync(interrupted.Id, token)).Failure);
            Assert.Equal("provider_outcome_unknown", (await queue.GetAsync(id, incident, interrupted.Id, token))!.Failure);
            Assert.Equal(IncidentStatus.Open, (await incidents.GetAsync(id, incident, true, token)).Incident.Status);

            var timed = await Claim(settings);
            var timedOut = await new InvestigationWorkflow(new CancelledProvider(), store, diagnostics, settings, TimeProvider.System)
                .ExecuteAsync(timed, baseline, token);
            Assert.Equal("provider_outcome_unknown", timedOut.Failure);
            await queue.FinishAsync(timed, timedOut, settings, token);
            Assert.Empty(await store.ActivityAsync(timed.Id, token));

            var audit = await db.Database.SqlQueryRaw<string>("SELECT [Action] AS [Value] FROM dbo.AuditRecords").ToListAsync(token);
            Assert.Contains("InvestigationToolDenied", audit);
            Assert.Contains("InvestigationToolExecuted", audit);
            Assert.Contains("InvestigationBudgetExhausted", audit);

            async Task<AnalysisLease> Claim(AnalysisSettings configured)
            {
                var key = Guid.NewGuid();
                var run = await queue.EnqueueAsync(id, incident, user, key, configured, token, true, "Check this incident.");
                Assert.Equal(run.Id, (await queue.EnqueueAsync(id, incident, user, key, configured, token, true, "Check this incident.")).Id);
                var lease = (await queue.ClaimAsync(configured, token))!;
                Assert.Equal(run.Id, lease.Id);
                Assert.Null(await queue.ReserveAsync(lease, configured, token));
                return lease;
            }

            async Task Grant() => await db.Database.ExecuteSqlInterpolatedAsync(
                $"INSERT dbo.ApplicationAccessGrants (UserId, ApplicationEnvironmentId, RoleId) VALUES ({user}, {id}, 3)", token);
        }, token);
    }

    private sealed class TestProvider(Func<int, ToolProposal> propose, Func<Task>? before = null) : IInvestigationProvider
    {
        public async Task<InvestigationReply> NextAsync(InvestigationTurn turn, CancellationToken token)
        {
            if (before is not null) await before();
            return new(new(null, InputTokens: 20, OutputTokens: 5), propose(turn.History.Count));
        }
    }

    private sealed class CancelledProvider : IInvestigationProvider
    {
        public Task<InvestigationReply> NextAsync(InvestigationTurn turn, CancellationToken token) =>
            Task.FromException<InvestigationReply>(new OperationCanceledException());
    }
}
