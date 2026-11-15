using System.Net;
using System.Net.Http.Json;
using System.Text;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using OpsPilot.Application.Access;
using OpsPilot.Application.Analysis;
using OpsPilot.Application.Telemetry;
using OpsPilot.Infrastructure.Persistence;
using OpsPilot.Infrastructure.Telemetry;
using Xunit;
using static OpsPilot.IntegrationTests.RegistrySecurityTests;

namespace OpsPilot.IntegrationTests;

public sealed class SqlLogWorkflowTests
{
    [Fact(Skip = "Requires two disposable SQL Server databases.",
        SkipType = typeof(SqlServerRegistryTests), SkipUnless = nameof(SqlServerRegistryTests.SqlServerConfigured))]
    public async Task PollsSyntheticSourceAndPreservesEvidenceAcrossRestart()
    {
        var token = TestContext.Current.CancellationToken;
        await SqlServerRegistryTests.WithDisposableDatabaseAsync(async sourceConnection =>
        {
            await using var sourceDb = new SqlConnection(sourceConnection);
            await sourceDb.OpenAsync(token);
            await ExecuteAsync(sourceDb, """
                CREATE TABLE dbo.Logs (
                    LogId int IDENTITY NOT NULL CONSTRAINT PK_Logs PRIMARY KEY CLUSTERED,
                    Level varchar(max) NULL, EventID varchar(50) NULL, Event varchar(max) NULL, EventData varchar(max) NULL,
                    CallSite varchar(max) NULL, Type varchar(max) NULL, Message varchar(max) NULL, StackTrace varchar(max) NULL,
                    InnerException varchar(max) NULL, LoggedOnDate datetime NULL, Username varchar(200) NULL, Host varchar(200) NULL
                );
                INSERT dbo.Logs (Level,Event,Message,Username,Host,LoggedOnDate) VALUES
                    ('Info','approved','SECRET-like-payload','synthetic-private-name','synthetic-private-host','2026-06-12T16:24:30.170'),
                    ('Error','unapproved-private-label','SECRET-like-payload','synthetic-private-name','synthetic-private-host','2026-07-01T11:03:26.363'),
                    (NULL,NULL,'SECRET-like-payload',NULL,NULL,NULL);
                """, token);
            var source = new AvailableReader(SqlApplicationLogReader.ForFixture(sourceConnection,
                new Dictionary<string, string> { ["approved"] = "Approved event" }));
            var relay = new RelayCapture();
            await SqlServerRegistryTests.WithDisposableDatabaseAsync(async opsConnection =>
            {
                WebApplicationFactory<Program> Factory() => CreateFactory(opsConnection).WithWebHostBuilder(builder =>
                {
                    builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(
                        new Dictionary<string, string?> { ["Telemetry:Collector:Url"] = "http://127.0.0.1:4318",
                            ["Telemetry:Collector:Token"] = new string('b',64) }));
                    builder.ConfigureServices(services =>
                    {
                        services.RemoveAll<ISqlLogReader>().AddSingleton<ISqlLogReader>(source);
                        services.RemoveAll<IHttpClientFactory>().AddSingleton<IHttpClientFactory>(relay);
                        services.RemoveAll<AnalysisSettings>().AddSingleton(new AnalysisSettings { Enabled = true });
                        services.RemoveAll<IAnalysisProvider>().AddSingleton<IAnalysisProvider, FixtureAnalysisProvider>();
                    });
                });
                string root;
                string incidents;
                string incident;
                long viewerId;
                long scopeId;

                using (var factory = Factory())
                {
                    long serviceId;
                    long otherScope;
                    await using (var scope = factory.Services.CreateAsyncScope())
                    {
                        var db = scope.ServiceProvider.GetRequiredService<OpsPilotDbContext>();
                        await db.GetService<IMigrator>().MigrateAsync("20261114182706_RetentionHolds", token);
                        await db.Database.ExecuteSqlRawAsync("""
                            INSERT dbo.Applications (Slug,DisplayName) VALUES ('preserved','Preserved');
                            INSERT dbo.Environments (Code,DisplayName) VALUES ('dev','Development'),('private','Private');
                            INSERT dbo.ApplicationEnvironments (ApplicationId,EnvironmentId)
                                SELECT ApplicationId,EnvironmentId FROM dbo.Applications CROSS JOIN dbo.Environments;
                            """, token);
                        await db.Database.MigrateAsync(token);
                        Assert.True(await db.Applications.AnyAsync(row => row.Slug == "preserved", token));
                        var scopes = await db.ApplicationEnvironments.Select(row => row.ApplicationEnvironmentId).Order().ToArrayAsync(token);
                        scopeId = scopes[0];
                        otherScope = scopes[1];
                        var identity = scope.ServiceProvider.GetRequiredService<IRegistryIdentityStore>();
                        await identity.RegisterSignInAsync(new(Issuer, "admin"), "Admin", token);
                        await identity.RegisterSignInAsync(new(Issuer, "viewer"), "Viewer", token);
                        var adminId = (await identity.FindActorAsync(new(Issuer, "admin"), token))!.UserId;
                        viewerId = (await identity.FindActorAsync(new(Issuer, "viewer"), token))!.UserId;
                        await db.Database.ExecuteSqlInterpolatedAsync($"""
                            INSERT dbo.UserRoles (UserId,RoleId) VALUES ({adminId},1);
                            INSERT dbo.ApplicationAccessGrants (UserId,ApplicationEnvironmentId,RoleId) VALUES ({viewerId},{scopeId},2);
                            """, token);
                        serviceId = (await scope.ServiceProvider.GetRequiredService<IServiceRegistry>()
                            .CreateAsync(adminId, scopeId, "fixture", "sql-source", token)).Service.ServiceRegistrationId;
                    }
                    using var admin = CreateClient(factory, "admin");
                    using var viewer = CreateClient(factory, "viewer");
                    await SetCsrfAsync(admin, token);
                    await SetCsrfAsync(viewer, token);
                    var list = $"/api/scopes/{scopeId}/sql-logs";
                    incidents = $"/api/scopes/{scopeId}/incidents";
                    var registration = new SqlLogRegistration(serviceId, new(Enabled: true, TimeZone: "UTC", PollSeconds: 5));
                    await ExpectAsync(viewer, HttpMethod.Post, list, HttpStatusCode.Forbidden, registration, token);
                    await ExpectAsync(admin, HttpMethod.Post, list, HttpStatusCode.Created, registration, token);
                    var registered = (await ReadAsync(admin, list, token))[0];
                    var id = registered.GetProperty("id").GetInt64();
                    root = list + "/" + id;
                    await ExpectAsync(admin, HttpMethod.Get, $"/api/scopes/{otherScope}/sql-logs/{id}/logs/1", HttpStatusCode.NotFound, null, token);
                    await EventuallyAsync(async () => (await ReadAsync(admin, list, token))[0].GetProperty("baselineLogId").ToString() == "3", token);
                    var historical = await ReadAsync(viewer, root, token);
                    Assert.Equal(3, historical.GetProperty("totals").GetProperty("total").GetInt32());
                    Assert.Equal(1, historical.GetProperty("totals").GetProperty("unknown").GetInt32());
                    Assert.DoesNotContain("SECRET", historical.GetRawText());
                    Assert.DoesNotContain("private-name", historical.GetRawText());
                    Assert.Contains("Approved event", (await ReadAsync(viewer, root + "/logs?eventName=Approved%20event", token)).GetRawText());
                    Assert.Equal(1, (await ReadAsync(viewer, root + "/logs?from=2026-07-01T00:00:00&to=2026-07-02T00:00:00&level=Error", token))
                        .GetProperty("items").GetArrayLength());
                    var page = await ReadAsync(viewer, root + "/logs?limit=1&order=Identifier", token);
                    var cursor = page.GetProperty("nextCursor").GetString();
                    var next = await ReadAsync(viewer, root + "/logs?limit=1&order=Identifier&cursor=" + cursor, token);
                    Assert.Equal(2, next.GetProperty("items")[0].GetProperty("logId").GetInt32());
                    Assert.Empty((await ReadAsync(admin, incidents, token)).GetProperty("items").EnumerateArray());
                    using var import = await admin.PostAsJsonAsync(root + "/backfill", new SqlLogBackfill(1, 3, true), token);
                    import.EnsureSuccessStatusCode();
                    using var preview = await admin.PostAsJsonAsync(root + "/backfill", new SqlLogBackfill(1, 3), token);
                    preview.EnsureSuccessStatusCode();
                    Assert.Contains("\"duplicates\":3", await preview.Content.ReadAsStringAsync(token));

                    await ExecuteAsync(sourceDb, """
                        SET IDENTITY_INSERT dbo.Logs ON;
                        INSERT dbo.Logs (LogId,Level,Message,LoggedOnDate) VALUES
                            (5,'Error','SECRET-live',DATEADD(second,-5,SYSUTCDATETIME())),
                            (6,'Error','SECRET-live',DATEADD(second,-4,SYSUTCDATETIME())),
                            (7,'Info','SECRET-live',DATEADD(second,-3,SYSUTCDATETIME()));
                        SET IDENTITY_INSERT dbo.Logs OFF;
                        """, token);
                    await EventuallyAsync(async () => (await ReadAsync(admin, list, token))[0].GetProperty("lastProcessedLogId").GetInt32() == 7, token);
                    Assert.Empty((await ReadAsync(admin, incidents, token)).GetProperty("items").EnumerateArray());
                    await ExecuteAsync(sourceDb, """
                        SET IDENTITY_INSERT dbo.Logs ON;
                        INSERT dbo.Logs (LogId,Level,Message,StackTrace,LoggedOnDate)
                        VALUES (4,'Error','SECRET-late','SECRET-stack',DATEADD(second,-7,SYSUTCDATETIME()));
                        SET IDENTITY_INSERT dbo.Logs OFF;
                        """, token);
                    await EventuallyAsync(async () => (await ReadAsync(admin, incidents, token)).GetProperty("items").GetArrayLength() == 1, token);
                    var item = (await ReadAsync(admin, incidents, token)).GetProperty("items")[0];
                    Assert.Equal(4, item.GetProperty("rule").GetInt32());
                    incident = incidents + "/" + item.GetProperty("id").GetInt64();
                    var evidence = (await ReadAsync(viewer, incident + "/evidence", token)).GetProperty("items");
                    Assert.Equal(3, evidence.GetArrayLength());
                    Assert.All(evidence.EnumerateArray(), row => Assert.Equal(SqlLogIdentity.Provider, row.GetProperty("provider").GetString()));
                    Assert.Contains("sql-log-" + id + "-4", evidence.GetRawText());
                    Assert.Contains("Application Log Error", (await ReadAsync(viewer, root + "/logs/4", token)).GetRawText());
                    Assert.DoesNotContain("SECRET", relay.Body);
                    Assert.Contains("opspilot.sql.log_id", relay.Body);

                    using var ordinary = await admin.PostAsJsonAsync(incident + "/analysis", new { idempotencyKey = Guid.NewGuid() }, token);
                    Assert.Equal(HttpStatusCode.Accepted, ordinary.StatusCode);
                    var analysisId = (await ordinary.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>(token)).GetProperty("id").GetInt64();
                    var analysisPath = incident + "/analysis/" + analysisId;
                    await EventuallyAsync(async () => (await ReadAsync(admin, analysisPath, token)).GetProperty("status").GetInt32() == 2, token);
                    Assert.Contains("sql-log-" + id + "-4", (await ReadAsync(admin, analysisPath + "/report", token)).GetRawText());

                    using var queued = await admin.PostAsJsonAsync(incident + "/analysis", new { idempotencyKey = Guid.NewGuid(), investigation = true }, token);
                    Assert.Equal(HttpStatusCode.Accepted, queued.StatusCode);
                    var run = (await queued.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>(token)).GetProperty("id").GetInt64();
                    var runPath = incident + "/analysis/" + run;
                    await EventuallyAsync(async () => (await ReadAsync(admin, runPath, token)).GetProperty("status").GetInt32() == 2, token);
                    var report = await ReadAsync(admin, runPath + "/report", token);
                    Assert.Contains("Confirmed", report.GetRawText(), StringComparison.OrdinalIgnoreCase);
                    Assert.Contains("authorized SQL source window", report.GetRawText());
                    Assert.DoesNotContain("SECRET", report.GetRawText());

                    source.Outage = true;
                    await ExpectAsync(viewer, HttpMethod.Get, root + "/logs", HttpStatusCode.ServiceUnavailable, null, token);
                    await EventuallyAsync(async () => (await ReadAsync(admin, list, token))[0].GetProperty("lastError").ValueKind ==
                        System.Text.Json.JsonValueKind.String, token);
                    source.Outage = false;
                }

                using (var restarted = Factory())
                {
                    using var operatorClient = CreateClient(restarted, "admin");
                    using var formerReader = CreateClient(restarted, "viewer");
                    await SetCsrfAsync(operatorClient, token);
                    var restored = await ReadAsync(operatorClient, root, token);
                    Assert.Equal(7, restored.GetProperty("source").GetProperty("lastProcessedLogId").GetInt32());
                    Assert.Single((await ReadAsync(operatorClient, incidents, token)).GetProperty("items").EnumerateArray());
                    await ExpectAsync(operatorClient, HttpMethod.Delete, $"/api/scopes/{scopeId}/grants/{viewerId}/2",
                        HttpStatusCode.NoContent, null, token);
                    await ExpectAsync(formerReader, HttpMethod.Get, root + "/logs/4", HttpStatusCode.NotFound, null, token);
                    await ExpectAsync(formerReader, HttpMethod.Get, incident + "/evidence", HttpStatusCode.NotFound, null, token);
                }

                var config = new ConfigurationManager();
                config["ConnectionStrings:OpsPilot"] = opsConnection;
                await using var persistence = new ServiceCollection().AddOpsPilotPersistence(config).BuildServiceProvider();
                await using var first = persistence.CreateAsyncScope();
                await using var second = persistence.CreateAsyncScope();
                var database = first.ServiceProvider.GetRequiredService<OpsPilotDbContext>();
                var left = first.ServiceProvider.GetRequiredService<ISqlLogStore>();
                var right = second.ServiceProvider.GetRequiredService<ISqlLogStore>();
                await database.Database.ExecuteSqlRawAsync("UPDATE dbo.SqlLogSources SET LastAttemptUtc = NULL, LeaseUntilUtc = NULL", token);
                var acquisitions = await Task.WhenAll(left.AcquireAsync("left", token), right.AcquireAsync("right", token));
                var original = Assert.Single(acquisitions.OfType<SqlLogLease>());
                await database.Database.ExecuteSqlRawAsync(
                    "UPDATE dbo.SqlLogSources SET LastAttemptUtc = NULL, LeaseUntilUtc = DATEADD(second,-1,SYSUTCDATETIME())", token);
                var replacement = (await right.AcquireAsync("replacement", token))!;
                Assert.True(replacement.Fence > original.Fence);
                Assert.False(await left.CommitAsync(original, 7, [], token));
                Assert.True(await right.CommitAsync(replacement, 7, [], token));
                await right.ReleaseAsync(replacement, null, token);
            }, token);
        }, token);
    }

    private static async Task ExecuteAsync(SqlConnection connection, string sql, CancellationToken token)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(token);
    }

    private static async Task EventuallyAsync(Func<Task<bool>> check, CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(30));
        while (!await check()) await Task.Delay(200, deadline.Token);
    }

    private sealed class RelayCapture : HttpMessageHandler, IHttpClientFactory
    {
        private string body = "";
        public string Body => Volatile.Read(ref body);
        public HttpClient CreateClient(string name) => new(this, disposeHandler: false) { BaseAddress = new Uri("http://localhost/") };
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (request.Content is not null)
                Volatile.Write(ref body, Encoding.UTF8.GetString(await request.Content.ReadAsByteArrayAsync(token)));
            return new(HttpStatusCode.OK);
        }
    }

    private sealed class AvailableReader(ISqlLogReader inner) : ISqlLogReader
    {
        private volatile bool outage;
        public bool Outage { set => outage = value; }
        public bool Configured => true;
        private void RequireAvailable()
        {
            if (outage) throw new SqlLogUnavailableException("Source permission denied");
        }
        public Task<int> HighWaterAsync(CancellationToken token)
        {
            RequireAvailable();
            return inner.HighWaterAsync(token);
        }
        public Task<SqlLogPage> SearchAsync(SqlLogQuery query, CancellationToken token)
        {
            RequireAvailable();
            return inner.SearchAsync(query, token);
        }
        public Task<SqlLogRow?> GetAsync(int logId, CancellationToken token) => inner.GetAsync(logId, token);
        public Task<SqlLogTotals> TotalsAsync(CancellationToken token) => inner.TotalsAsync(token);
        public Task<IReadOnlyList<SqlLogRow>> BatchAsync(int after, int through, int limit, CancellationToken token) =>
            inner.BatchAsync(after, through, limit, token);
    }
}
