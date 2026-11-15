using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using IncidentPrism.Application.Registry;
using IncidentPrism.Infrastructure.Persistence;
using Xunit;

namespace IncidentPrism.IntegrationTests;

public sealed class PersistenceFoundationTests(WebApplicationFactory<Program> factory)
    : IClassFixture<WebApplicationFactory<Program>>
{
    [Fact]
    public void SqlServerModelAndScopedRegistryAreRegisteredWithoutAConnection()
    {
        using var host = WithConnectionString(null);
        using var scope = host.Services.CreateScope();
        var services = scope.ServiceProvider;
        var database = services.GetRequiredService<OpsPilotDbContext>();

        Assert.Same(database, services.GetRequiredService<OpsPilotDbContext>());
        using var otherScope = host.Services.CreateScope();
        Assert.NotSame(database, otherScope.ServiceProvider.GetRequiredService<OpsPilotDbContext>());
        Assert.NotNull(services.GetRequiredService<ApplicationRegistry>());
        Assert.True(database.Database.IsSqlServer());
        Assert.Equal(30, database.Database.GetCommandTimeout());
        Assert.Null(database.Database.GetConnectionString());

        var model = database.Model;
        Assert.Equal(26, model.GetEntityTypes().Count());
        var source = Assert.Single(model.GetEntityTypes(), entity => entity.GetTableName() == "SqlLogSources");
        Assert.Equal(2, source.GetForeignKeys().Count());
        Assert.Contains(source.GetIndexes(), index => index.IsUnique &&
            index.Properties.Select(property => property.Name).SequenceEqual(["Adapter"]));
        var processed = Assert.Single(model.GetEntityTypes(), entity => entity.GetTableName() == "ProcessedSqlLogs");
        Assert.Equal(["SourceId", "LogId"], processed.FindPrimaryKey()!.Properties.Select(property => property.Name));
        var service = Assert.Single(model.GetEntityTypes(), entity => entity.GetTableName() == "ServiceRegistrations");
        Assert.Equal(DeleteBehavior.NoAction, Assert.Single(service.GetForeignKeys()).DeleteBehavior);
        Assert.Equal(2, service.GetIndexes().Count(index => index.IsUnique));
        var link = model.FindEntityType(typeof(ApplicationEnvironment))!;
        Assert.Equal("ApplicationEnvironments", link.GetTableName());
        Assert.Equal(nameof(ApplicationEnvironment.ApplicationEnvironmentId), link.FindPrimaryKey()!.Properties.Single().Name);
        Assert.Equal(2, link.GetForeignKeys().Count());
        Assert.All(link.GetForeignKeys(), key => Assert.Equal(DeleteBehavior.NoAction, key.DeleteBehavior));
        Assert.Contains(link.GetIndexes(), index => index.IsUnique &&
            index.Properties.Select(property => property.Name).SequenceEqual(
                [nameof(ApplicationEnvironment.ApplicationId), nameof(ApplicationEnvironment.EnvironmentId)]));
        Assert.Contains(link.GetIndexes(), index =>
            index.Properties.Select(property => property.Name).SequenceEqual([nameof(ApplicationEnvironment.EnvironmentId)]));
    }

    [Fact]
    public async Task RegistryReportsMissingConfigurationOnUse()
    {
        using var host = WithConnectionString(null);
        using var scope = host.Services.CreateScope();
        var registry = scope.ServiceProvider.GetRequiredService<ApplicationRegistry>();

        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => registry.FindActiveScopeIdAsync("payments", "qa", TestContext.Current.CancellationToken));

        Assert.Contains("ConnectionStrings:OpsPilot", error.Message);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("Server=tcp:127.0.0.1,1;Database=Unreachable;Integrated Security=true;Connect Timeout=1;Connect Retry Count=0")]
    public async Task LivenessWorksWithoutDatabaseConnectivity(string? connectionString)
    {
        using var host = WithConnectionString(connectionString);
        using var client = host.CreateClient();
        using var response = await client.GetAsync("/health/live", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("{\"status\":\"Healthy\"}", await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    private WebApplicationFactory<Program> WithConnectionString(string? connectionString) =>
        factory.WithWebHostBuilder(builder => builder.ConfigureAppConfiguration(
            (_, configuration) => configuration.AddInMemoryCollection(
                new Dictionary<string, string?> { ["ConnectionStrings:OpsPilot"] = connectionString })));
}
