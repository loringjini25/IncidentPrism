using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using IncidentPrism.Application.Registry;
using IncidentPrism.Infrastructure.Persistence;
using Xunit;

namespace IncidentPrism.IntegrationTests;

public sealed class SqlServerRegistryTests
{
    private const string ConnectionVariable = "OPSPILOT_TEST_SQLSERVER";

    public static bool SqlServerConfigured =>
        !string.IsNullOrWhiteSpace(System.Environment.GetEnvironmentVariable(ConnectionVariable));

    [Fact(Skip = "Set OPSPILOT_TEST_SQLSERVER to a SQL Server master connection for disposable integration databases.",
        SkipUnless = nameof(SqlServerConfigured))]
    public async Task MigrationsCreateTheSchemaAndRegistryReadsPersistedScopes()
    {
        var token = TestContext.Current.CancellationToken;
        await WithDisposableDatabaseAsync(async connection =>
        {
            using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
                builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(
                    new Dictionary<string, string?> { ["ConnectionStrings:OpsPilot"] = connection })));

            await VerifyRegistryAsync(factory, token);
        }, token);
    }

    internal static async Task WithDisposableDatabaseAsync(Func<string, Task> test, CancellationToken token)
    {
        var server = new SqlConnectionStringBuilder(System.Environment.GetEnvironmentVariable(ConnectionVariable));
        if (!string.Equals(server.InitialCatalog, "master", StringComparison.OrdinalIgnoreCase)
            || !string.IsNullOrWhiteSpace(server.AttachDBFilename))
        {
            throw new InvalidOperationException(
                "OPSPILOT_TEST_SQLSERVER must select master without attaching a database file.");
        }

        server.Pooling = false;
        var databaseName = $"OpsPilot_Test_{Guid.NewGuid():N}";
        await using var admin = new SqlConnection(server.ConnectionString);
        await admin.OpenAsync(token);
        if (System.Environment.GetEnvironmentVariable("OPSPILOT_TEST_SQL_MAJOR") is { Length: > 0 } major)
            Assert.Equal(major, admin.ServerVersion.Split('.')[0]);
        await ExecuteAdminAsync(admin, $"CREATE DATABASE [{databaseName}]", token);

        try
        {
            await ExecuteAdminAsync(admin, $"ALTER DATABASE [{databaseName}] SET COMPATIBILITY_LEVEL = 160", token);
            server.InitialCatalog = databaseName;

            await test(server.ConnectionString);
        }
        finally
        {
            await ExecuteAdminAsync(admin, $"DROP DATABASE [{databaseName}]", CancellationToken.None);
        }
    }

    private static async Task VerifyRegistryAsync(WebApplicationFactory<Program> factory, CancellationToken token)
    {
            long scopeId;
            long applicationId;
            long environmentId;

            await using (var writeScope = factory.Services.CreateAsyncScope())
            {
                var database = writeScope.ServiceProvider.GetRequiredService<OpsPilotDbContext>();
                Assert.Empty(await database.Database.GetAppliedMigrationsAsync(token));
                await database.Database.MigrateAsync(token);
                await database.Database.MigrateAsync(token);
                Assert.Collection(await database.Database.GetAppliedMigrationsAsync(token),
                    migration => Assert.EndsWith("_InitialApplicationRegistry", migration),
                    migration => Assert.EndsWith("_RegistryAccessAndAudit", migration),
                    migration => Assert.EndsWith("_MonitoredServiceRegistry", migration),
                    migration => Assert.EndsWith("_IncidentLifecycleAndDetection", migration),
                    migration => Assert.EndsWith("_AiIncidentAnalysis", migration),
                    migration => Assert.EndsWith("_KnowledgeBase", migration),
                    migration => Assert.EndsWith("_ReadOnlyInvestigation", migration),
                    migration => Assert.EndsWith("_RetentionHolds", migration),
                    migration => Assert.EndsWith("_SqlApplicationLogMonitoring", migration),
                    migration => Assert.EndsWith("_DynamicSqlLogSources", migration));

                var application = new MonitoredApplication("Payments-API", "Payments API");
                var environment = new DeploymentEnvironment("QA", "Quality assurance");
                database.AddRange(application, environment);
                await database.SaveChangesAsync(token);

                applicationId = application.ApplicationId;
                environmentId = environment.EnvironmentId;
                var scope = new ApplicationEnvironment(applicationId, environmentId);
                database.Add(scope);
                await database.SaveChangesAsync(token);
                scopeId = scope.ApplicationEnvironmentId;
                Assert.True(scopeId > 0);
            }

            await using (var readScope = factory.Services.CreateAsyncScope())
            {
                var registry = readScope.ServiceProvider.GetRequiredService<ApplicationRegistry>();
                Assert.Equal(scopeId, await registry.FindActiveScopeIdAsync(" PAYMENTS-API ", "qA", token));
                Assert.Null(await registry.FindActiveScopeIdAsync("payments-api", "missing", token));

                var database = readScope.ServiceProvider.GetRequiredService<OpsPilotDbContext>();
                var application = await database.Applications.SingleAsync(token);
                application.Archive(new DateTimeOffset(2026, 11, 13, 10, 0, 0, TimeSpan.FromHours(1)));
                await database.SaveChangesAsync(token);
                database.ChangeTracker.Clear();
                var archived = await database.Applications.SingleAsync(token);
                Assert.Equal(DateTimeKind.Utc, archived.ArchivedUtc!.Value.Kind);
                Assert.Equal(new DateTime(2026, 11, 13, 9, 0, 0, DateTimeKind.Utc), archived.ArchivedUtc);
                Assert.Null(await registry.FindActiveScopeIdAsync("payments-api", "qa", token));

                // Use SQL directly here to verify database collation independently of model normalization.
                await AssertSqlErrorAsync(2601, () => database.Database.ExecuteSqlInterpolatedAsync(
                    $"INSERT INTO [Applications] ([Slug], [DisplayName]) VALUES ({"PAYMENTS-API"}, {"Duplicate"})", token));
                await AssertSqlErrorAsync(2601, () => database.Database.ExecuteSqlInterpolatedAsync(
                    $"INSERT INTO [Environments] ([Code], [DisplayName]) VALUES ({"Qa"}, {"Duplicate"})", token));
                await AssertSqlErrorAsync(2601, () => database.Database.ExecuteSqlInterpolatedAsync(
                    $"INSERT INTO [ApplicationEnvironments] ([ApplicationId], [EnvironmentId]) VALUES ({applicationId}, {environmentId})", token));
                await AssertSqlErrorAsync(547, () => database.Database.ExecuteSqlInterpolatedAsync(
                    $"INSERT INTO [ApplicationEnvironments] ([ApplicationId], [EnvironmentId]) VALUES ({long.MaxValue}, {environmentId})", token));
                await AssertSqlErrorAsync(547, () => database.Database.ExecuteSqlInterpolatedAsync(
                    $"INSERT INTO [ApplicationEnvironments] ([ApplicationId], [EnvironmentId]) VALUES ({applicationId}, {long.MaxValue})", token));
                await AssertSqlErrorAsync(547, () => database.Database.ExecuteSqlInterpolatedAsync(
                    $"DELETE FROM [Applications] WHERE [ApplicationId] = {applicationId}", token));
                await AssertSqlErrorAsync(547, () => database.Database.ExecuteSqlInterpolatedAsync(
                    $"DELETE FROM [Environments] WHERE [EnvironmentId] = {environmentId}", token));
            }
    }

    private static async Task ExecuteAdminAsync(SqlConnection connection, string sql, CancellationToken token)
    {
        await using var command = new SqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(token);
    }

    private static async Task AssertSqlErrorAsync(int number, Func<Task> operation)
    {
        var error = await Assert.ThrowsAsync<SqlException>(operation);
        Assert.Equal(number, error.Number);
    }
}
