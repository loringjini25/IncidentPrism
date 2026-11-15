using System.Diagnostics;
using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using IncidentPrism.Api.Health;
using IncidentPrism.Infrastructure.Persistence;
using Xunit;
using static IncidentPrism.IntegrationTests.RegistrySecurityTests;

namespace IncidentPrism.IntegrationTests;

public sealed class OperationsTests(ITestOutputHelper output)
{
    [Fact]
    public async Task PublicHealthDoesNotExposeDependencyDetailsAndOpsRequiresIdentity()
    {
        using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder => builder.UseEnvironment("Production"));
        using var client = CreateClient(factory);
        var token = TestContext.Current.CancellationToken;
        using var live = await client.GetAsync("/health/live", token);
        Assert.Equal(HttpStatusCode.OK, live.StatusCode);
        Assert.Contains("script-src 'self'", live.Headers.GetValues("Content-Security-Policy").Single());
        Assert.Equal("nosniff", live.Headers.GetValues("X-Content-Type-Options").Single());
        using var ready = await client.GetAsync("/health/ready", token);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, ready.StatusCode);
        Assert.Equal("Unavailable", System.Text.Json.JsonDocument.Parse(await ready.Content.ReadAsStringAsync(token))
            .RootElement.GetProperty("status").GetString());
        using var protectedResponse = await client.GetAsync("/api/operations", token);
        Assert.Equal(HttpStatusCode.Unauthorized, protectedResponse.StatusCode);
    }

    [Fact]
    public async Task OperationalAlertsDeduplicateAndRecoverAfterCollectorOutage()
    {
        var relay = new CollectorProbe();
        using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(
                new Dictionary<string, string?> { ["Operations:Enabled"] = "true", ["Operations:IntervalSeconds"] = "5",
                    ["Telemetry:Collector:Url"] = "http://127.0.0.1:4318", ["Telemetry:Collector:Token"] = new string('a', 64),
                    ["Operations:CollectorHealth"] = "http://127.0.0.1:13133/" }));
            builder.ConfigureServices(services => services.RemoveAll<IHttpClientFactory>().AddSingleton<IHttpClientFactory>(relay));
        });
        var state = factory.Services.GetRequiredService<OperationsState>();
        var token = TestContext.Current.CancellationToken;
        await Wait(() => state.Snapshot.Alerts.Any(item => item.Id == "collector.unavailable"));
        Assert.Equal("Unavailable", state.Snapshot.Collector);
        state.Unavailable();
        await Wait(() => state.Snapshot.Alerts.Any(item => item.Id == "ingest.unavailable"));
        Assert.Single(state.Snapshot.Alerts, item => item.Id == "collector.unavailable");
        relay.Recover();
        await Wait(() => state.Snapshot.Alerts.Any(item => item.Id == "collector.unavailable" && item.State == "Recovered"));
        Assert.Equal("Healthy", state.Snapshot.Collector);

        async Task Wait(Func<bool> predicate)
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(12));
            while (!predicate()) await Task.Delay(50, deadline.Token);
        }
    }

    private sealed class CollectorProbe : HttpMessageHandler, IHttpClientFactory
    {
        private int available;
        public void Recover() => Volatile.Write(ref available, 1);
        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(Volatile.Read(ref available) == 1 ? HttpStatusCode.OK : HttpStatusCode.ServiceUnavailable));
    }

    [Fact(Skip = "Set OPSPILOT_TEST_SQLSERVER for the disposable SQL maintenance drill.",
        SkipType = typeof(SqlServerRegistryTests), SkipUnless = nameof(SqlServerRegistryTests.SqlServerConfigured))]
    public async Task UpgradeRetentionBackupRestoreAndRollbackUseDisposableDatabase()
    {
        var token = TestContext.Current.CancellationToken;
        await SqlServerRegistryTests.WithDisposableDatabaseAsync(async connection =>
        {
            var settings = new SqlConnectionStringBuilder(connection);
            using var factory = CreateFactory(connection).WithWebHostBuilder(builder =>
                builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
                { ["Operations:Enabled"] = "true", ["Operations:IntervalSeconds"] = "5" })));
            await using var scope = factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<OpsPilotDbContext>();
            await db.GetService<IMigrator>().MigrateAsync("20261114173423_ReadOnlyInvestigation", token);
            await db.Database.ExecuteSqlRawAsync("""
                INSERT dbo.Applications (Slug,DisplayName) VALUES ('recovery','Recovery drill');
                INSERT dbo.Environments (Code,DisplayName) VALUES ('dev','Development');
                INSERT dbo.ApplicationEnvironments (ApplicationId,EnvironmentId)
                SELECT ApplicationId,EnvironmentId FROM dbo.Applications CROSS JOIN dbo.Environments;
                INSERT dbo.Incidents (ScopeId,Title,Status,Severity,Origin,OpenedUtc,UpdatedUtc,ResolvedUtc)
                SELECT ApplicationEnvironmentId, x.Title, x.Status,2,0, DATEADD(day,-500,SYSUTCDATETIME()),
                    DATEADD(day,-500,SYSUTCDATETIME()), CASE WHEN x.Status=3 THEN DATEADD(day,-500,SYSUTCDATETIME()) END
                FROM dbo.ApplicationEnvironments CROSS JOIN (VALUES ('expired',3),('held',3),('active',0)) x(Title,Status);
                INSERT dbo.AuditRecords ([Action],ResourceType,ResourceId,Outcome,OccurredUtc)
                VALUES ('Synthetic','Drill',0,'Succeeded',DATEADD(day,-500,SYSUTCDATETIME()));
                """, token);
            await db.Database.MigrateAsync(token);
            await db.Database.ExecuteSqlRawAsync("""
                INSERT dbo.RetentionHolds (IncidentId,HeldUtc) SELECT Id,SYSUTCDATETIME() FROM dbo.Incidents WHERE Title='held';
                """, token);
            var script = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "operations", "retention.sql"), token);
            script = script.Replace("$(Target)", settings.InitialCatalog).Replace("$(Batch)", "20")
                .Replace("$(IncidentDays)", "365").Replace("$(AiDays)", "90").Replace("$(AuditDays)", "365");
            await db.Database.ExecuteSqlRawAsync(script.Replace("$(Apply)", "0"), token);
            Assert.Equal(3, await IncidentCount(db, token));
            await db.Database.ExecuteSqlRawAsync(script.Replace("$(Apply)", "1"), token);
            Assert.Equal(2, await IncidentCount(db, token));
            Assert.Equal("active,held", await db.Database.SqlQueryRaw<string>(
                "SELECT STRING_AGG(Title,',') WITHIN GROUP (ORDER BY Title) AS [Value] FROM dbo.Incidents").SingleAsync(token));

            var monitor = factory.Services.GetRequiredService<OperationsState>();
            var watch = Stopwatch.StartNew();
            while (monitor.Snapshot.Retention != "Completed" && watch.Elapsed < TimeSpan.FromSeconds(15))
                await Task.Delay(100, token);
            Assert.Equal("Healthy", monitor.Snapshot.Sql);
            Assert.Equal("Completed", monitor.Snapshot.Retention);

            var runtime = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "operations", "runtime-role.sql"), token);
            await db.Database.ExecuteSqlRawAsync(runtime, token);
            await db.Database.ExecuteSqlRawAsync("""
                CREATE USER OpsPilotRoleTest WITHOUT LOGIN;
                ALTER ROLE OpsPilotRuntime ADD MEMBER OpsPilotRoleTest;
                EXECUTE AS USER='OpsPilotRoleTest';
                DECLARE @read int=HAS_PERMS_BY_NAME('dbo.Incidents','OBJECT','SELECT'),
                    @delete int=HAS_PERMS_BY_NAME('dbo.Incidents','OBJECT','DELETE'),
                    @alter int=HAS_PERMS_BY_NAME('dbo.Incidents','OBJECT','ALTER');
                REVERT;
                IF @read<>1 OR @delete<>0 OR @alter<>0 THROW 51000,'Runtime role is overprivileged or incomplete.',1;
                """, token);

            var source = settings.InitialCatalog;
            settings.InitialCatalog = "master";
            await using var sql = new SqlConnection(settings.ConnectionString);
            await sql.OpenAsync(token);
            var directory = await Scalar("SELECT CONVERT(nvarchar(1024),SERVERPROPERTY('InstanceDefaultBackupPath'))");
            Assert.False(string.IsNullOrWhiteSpace(directory));
            var separator = directory.Contains('\\') ? '\\' : '/';
            directory = directory.TrimEnd('/', '\\') + separator;
            var backup = directory + source + ".bak";
            var destination = "OpsPilot_Restore_" + Guid.NewGuid().ToString("N");
            var data = directory + destination + ".mdf";
            var log = directory + destination + ".ldf";
            var backupAt = DateTimeOffset.UtcNow;
            await Command($"BACKUP DATABASE [{source}] TO DISK={Literal(backup)} WITH COPY_ONLY,CHECKSUM,COMPRESSION");
            await Command($"RESTORE VERIFYONLY FROM DISK={Literal(backup)} WITH CHECKSUM");
            await db.Database.ExecuteSqlRawAsync("UPDATE dbo.Incidents SET Title='post-backup' WHERE Title='active'", token);
            var restore = Stopwatch.StartNew();
            try
            {
                await Command($"RESTORE DATABASE [{destination}] FROM DISK={Literal(backup)} WITH CHECKSUM, RECOVERY," +
                    $" MOVE {Literal(source)} TO {Literal(data)}, MOVE {Literal(source + "_log")} TO {Literal(log)}");
                await Command($"DBCC CHECKDB ([{destination}]) WITH NO_INFOMSGS, ALL_ERRORMSGS");
                Assert.Equal("active,held", await Scalar(
                    $"SELECT STRING_AGG(Title,',') WITHIN GROUP (ORDER BY Title) FROM [{destination}].dbo.Incidents"));
                Assert.Equal("post-backup", await Scalar($"SELECT Title FROM [{source}].dbo.Incidents WHERE Status=0"));
                output.WriteLine($"Verified separate restore in {restore.Elapsed.TotalMilliseconds:F0} ms from a full backup started {backupAt:O}. Post-backup marker stayed outside the restored point.");
            }
            finally
            {
                await Command($"IF DB_ID('{destination}') IS NOT NULL DROP DATABASE [{destination}]", CancellationToken.None);
                await Command("EXEC msdb.dbo.sp_delete_database_backuphistory @database_name=" + Literal(source), CancellationToken.None);
            }

            async Task<string> Scalar(string query)
            {
                await using var command = new SqlCommand(query, sql) { CommandTimeout = 60 };
                return (string)(await command.ExecuteScalarAsync(token))!;
            }

            async Task Command(string query, CancellationToken? cancellation = null)
            {
                await using var command = new SqlCommand(query, sql) { CommandTimeout = 90 };
                await command.ExecuteNonQueryAsync(cancellation ?? token);
            }
        }, token);
    }

    private static Task<int> IncidentCount(OpsPilotDbContext db, CancellationToken token) =>
        db.Database.SqlQueryRaw<int>("SELECT COUNT(*) AS [Value] FROM dbo.Incidents").SingleAsync(token);

    private static string Literal(string value) => "N'" + value.Replace("'", "''", StringComparison.Ordinal) + "'";
}
