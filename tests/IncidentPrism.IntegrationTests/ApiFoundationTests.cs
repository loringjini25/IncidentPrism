using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using IncidentPrism.Api.Configuration;
using IncidentPrism.Api.Health;
using Xunit;

namespace IncidentPrism.IntegrationTests;

public sealed class ApiFoundationTests(WebApplicationFactory<Program> factory)
    : IClassFixture<WebApplicationFactory<Program>>
{
    [Fact]
    public async Task LivenessReturnsHealthyJson()
    {
        using var client = factory.CreateClient();
        using var response = await client.GetAsync("/health/live", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
        Assert.True(response.Headers.CacheControl?.NoStore);
        var body = await response.Content.ReadFromJsonAsync<LivenessResponse>(TestContext.Current.CancellationToken);
        Assert.Equal(new LivenessResponse("Healthy"), body);
    }

    [Fact]
    public void StartupBindsTheConfiguredServiceName()
    {
        var options = factory.Services.GetRequiredService<IOptions<OpsPilotOptions>>();
        Assert.Equal("IncidentPrism API", options.Value.ServiceName);
    }

    [Fact]
    public void StartupRejectsInvalidServiceName()
    {
        using var invalidHost = factory.WithWebHostBuilder(builder => builder.ConfigureAppConfiguration(
            (_, configuration) => configuration.AddInMemoryCollection(
                new Dictionary<string, string?> { ["OpsPilot:ServiceName"] = " " })));

        var error = Assert.Throws<OptionsValidationException>(() => invalidHost.CreateClient());
        Assert.Contains(OpsPilotOptions.ServiceNameValidationMessage, error.Failures);
    }

    [Fact]
    public async Task DevelopmentDocumentationRequiresAnAuthenticatedSession()
    {
        using var development = factory.WithWebHostBuilder(builder => builder.UseEnvironment("Development"));
        using var client = development.CreateClient();
        var token = TestContext.Current.CancellationToken;
        foreach (var path in new[] { "/swagger", "/swagger/incidentprism.js", "/swagger/swagger-ui-bundle.js", "/openapi/v1.json" })
            await RegistrySecurityTests.ExpectAsync(client, HttpMethod.Get, path, HttpStatusCode.Unauthorized, null, token);
    }

    [Fact]
    public async Task ProductionDoesNotExposeOpenApi()
    {
        using var production = factory.WithWebHostBuilder(builder => builder.UseEnvironment("Production"));
        using var client = production.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") });
        using var response = await client.GetAsync("/openapi/v1.json", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task UnhandledExceptionsReturnProblemDetails()
    {
        using var production = factory.WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Production");
            builder.ConfigureServices(services => services.AddSingleton<IStartupFilter, ThrowingEndpoint>());
        });
        using var client = production.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") });
        using var response = await client.GetAsync("/test-error", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        Assert.Equal(500, body.GetProperty("status").GetInt32());
        Assert.False(body.TryGetProperty("detail", out _));
    }

    private sealed class ThrowingEndpoint : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            next(app);
            app.Run(_ => throw new InvalidOperationException("Test exception"));
        };
    }
}
