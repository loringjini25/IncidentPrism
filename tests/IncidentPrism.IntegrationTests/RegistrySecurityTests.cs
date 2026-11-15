using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using IncidentPrism.Application.Access;
using IncidentPrism.Infrastructure.Persistence;
using Xunit;

namespace IncidentPrism.IntegrationTests;

public sealed class RegistrySecurityTests
{
    internal const string Issuer = "https://test-issuer.invalid";
    private const string Scheme = "RegistryTest";

    [Fact]
    public async Task AnonymousRequestsReturnUnauthorizedWithoutDatabase()
    {
        using var factory = new WebApplicationFactory<Program>();
        using var client = CreateClient(factory);
        using var response = await client.GetAsync("/api/applications", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Null(response.Headers.Location);
    }

    [Fact]
    public async Task UnconfiguredOidcCannotIssueASession()
    {
        using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
            builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(
                new Dictionary<string, string?> { ["Authentication:Oidc:Enabled"] = "false" })));
        using var client = CreateClient(factory);
        var session = await ReadAsync(client, "/auth/session", TestContext.Current.CancellationToken);
        Assert.False(session.GetProperty("signedIn").GetBoolean());
        Assert.False(session.GetProperty("canSignIn").GetBoolean());
        using var response = await client.GetAsync("/auth/login", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
    }

    [Fact]
    public async Task ProductionRedirectsProtectedHttpButKeepsProcessLiveness()
    {
        using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder => builder.UseEnvironment("Production"));
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false, BaseAddress = new Uri("http://localhost")
        });
        var token = TestContext.Current.CancellationToken;
        using var protectedResponse = await client.GetAsync("/api/applications", token);
        Assert.Equal(HttpStatusCode.TemporaryRedirect, protectedResponse.StatusCode);
        Assert.Equal("https", protectedResponse.Headers.Location?.Scheme);
        using var live = await client.GetAsync("/health/live", token);
        Assert.Equal(HttpStatusCode.OK, live.StatusCode);
    }

    [Theory]
    [InlineData("Production")]
    [InlineData("Staging")]
    public async Task DocumentationIsUnavailableOutsideDevelopment(string environment)
    {
        using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder => builder.UseEnvironment(environment));
        using var client = CreateClient(factory);
        var token = TestContext.Current.CancellationToken;
        foreach (var path in new[] { "/swagger", "/swagger/swagger-ui-bundle.js", "/openapi/v1.json" })
            await ExpectAsync(client, HttpMethod.Get, path, HttpStatusCode.NotFound, null, token);
        Assert.False((await ReadAsync(client, "/auth/session", token)).GetProperty("apiDocumentationAvailable").GetBoolean());
    }

    [Fact(Skip = "Set OPSPILOT_TEST_SQLSERVER to enable isolated SQL Server integration.",
        SkipType = typeof(SqlServerRegistryTests), SkipUnless = nameof(SqlServerRegistryTests.SqlServerConfigured))]
    public async Task RegistryWorkflowEnforcesScopesAndCommitsAuditsWithChanges()
    {
        var token = TestContext.Current.CancellationToken;
        await SqlServerRegistryTests.WithDisposableDatabaseAsync(async connection =>
        {
            using var factory = CreateFactory(connection);
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<OpsPilotDbContext>();
                await db.GetService<IMigrator>().MigrateAsync("20261113171531_InitialApplicationRegistry", token);
                await db.Database.ExecuteSqlRawAsync(
                    "INSERT INTO dbo.Applications (Slug, DisplayName) VALUES ('preserved-app', 'Preserved')", token);
                await db.Database.MigrateAsync(token);
                Assert.True(await db.Applications.AnyAsync(app => app.Slug == "preserved-app", token));
                var identities = scope.ServiceProvider.GetRequiredService<IRegistryIdentityStore>();
                await identities.RegisterSignInAsync(new(Issuer, "admin"), "Test Admin", token);
                await identities.RegisterSignInAsync(new(Issuer, "viewer"), "Test Viewer", token);
                await identities.RegisterSignInAsync(new(Issuer, "disabled"), "Disabled User", token);
                await db.Database.ExecuteSqlInterpolatedAsync(
                    $"INSERT INTO dbo.UserRoles (UserId, RoleId) SELECT UserId, {RegistryRoles.Admin} FROM dbo.Users WHERE Issuer = {Issuer} AND Subject = {"admin"}", token);
                await db.Database.ExecuteSqlInterpolatedAsync(
                    $"UPDATE dbo.Users SET DisabledUtc = SYSUTCDATETIME() WHERE Issuer = {Issuer} AND Subject = {"disabled"}", token);
            }

            using var admin = CreateClient(factory, "admin");
            using var viewer = CreateClient(factory, "viewer");
            using var unknown = CreateClient(factory, "unknown");
            using var disabled = CreateClient(factory, "disabled");
            foreach (var path in new[] { "/swagger/index.html", "/swagger/incidentprism.js", "/openapi/v1.json" })
                await ExpectAsync(viewer, HttpMethod.Get, path, HttpStatusCode.Forbidden, null, token);
            Assert.False((await ReadAsync(viewer, "/auth/session", token)).GetProperty("apiDocumentationAvailable").GetBoolean());
            var document = await ReadAsync(admin, "/openapi/v1.json", token);
            Assert.Equal("IncidentPrism API", document.GetProperty("info").GetProperty("title").GetString());
            var liveness = document.GetProperty("paths").GetProperty("/health/live").GetProperty("get");
            Assert.True(liveness.GetProperty("responses").TryGetProperty("200", out _));
            var creation = document.GetProperty("paths").GetProperty("/api/environments").GetProperty("post");
            Assert.Equal("Environments", creation.GetProperty("tags")[0].GetString());
            Assert.True(creation.GetProperty("responses").GetProperty("201").TryGetProperty("content", out _));
            Assert.Contains("X-CSRF-TOKEN", creation.GetProperty("description").GetString());
            await ExpectAsync(unknown, HttpMethod.Get, "/api/applications", HttpStatusCode.Forbidden, null, token);
            await ExpectAsync(disabled, HttpMethod.Get, "/api/environments", HttpStatusCode.Forbidden, null, token);
            await ExpectAsync(viewer, HttpMethod.Post, "/api/applications", HttpStatusCode.Forbidden, new { slug = "forged", displayName = "Forged" }, token);
            await ExpectAsync(admin, HttpMethod.Post, "/api/applications", HttpStatusCode.BadRequest, new { slug = "csrf", displayName = "Missing token" }, token);
            await ExpectAsync(admin, HttpMethod.Post, "/auth/logout", HttpStatusCode.BadRequest, null, token);
            await SetCsrfAsync(admin, token);
            Assert.True((await ReadAsync(admin, "/auth/session", token)).GetProperty("apiDocumentationAvailable").GetBoolean());
            await ExpectAsync(admin, HttpMethod.Post, "/api/applications", HttpStatusCode.BadRequest, new { slug = "invalid slug", displayName = "Invalid" }, token);
            await ExpectAsync(admin, HttpMethod.Post, "/api/applications", HttpStatusCode.Created, new { slug = "Payments", displayName = "Payments" }, token);
            await ExpectAsync(admin, HttpMethod.Post, "/api/applications", HttpStatusCode.Conflict, new { slug = "payments", displayName = "Duplicate" }, token);

            var applications = await ReadAsync(admin, "/api/applications", token);
            var app = applications.EnumerateArray().Single(item => item.GetProperty("slug").GetString() == "payments");
            var applicationUrl = "/api/applications/" + app.GetProperty("applicationId").GetInt64();
            var other = applications.EnumerateArray().Single(item => item.GetProperty("slug").GetString() == "preserved-app");
            var otherUrl = "/api/applications/" + other.GetProperty("applicationId").GetInt64();
            Assert.Empty((await ReadAsync(viewer, "/api/applications", token)).EnumerateArray());
            await ExpectAsync(viewer, HttpMethod.Get, applicationUrl, HttpStatusCode.NotFound, null, token);
            await ExpectAsync(admin, HttpMethod.Put, applicationUrl, HttpStatusCode.NoContent, new { displayName = "Payments API" }, token);

            await ExpectAsync(admin, HttpMethod.Post, "/api/environments", HttpStatusCode.Created, new { code = "qa", displayName = "QA" }, token);
            await ExpectAsync(admin, HttpMethod.Post, "/api/environments", HttpStatusCode.Created, new { code = "prod", displayName = "Production" }, token);
            var environments = await ReadAsync(admin, "/api/environments", token);
            var qa = environments.EnumerateArray().Single(item => item.GetProperty("code").GetString() == "qa").GetProperty("environmentId").GetInt64();
            var prod = environments.EnumerateArray().Single(item => item.GetProperty("code").GetString() == "prod").GetProperty("environmentId").GetInt64();
            await ExpectAsync(admin, HttpMethod.Put, $"/api/environments/{qa}", HttpStatusCode.NoContent, new { displayName = "Quality assurance" }, token);
            await ExpectAsync(admin, HttpMethod.Post, applicationUrl + "/environments", HttpStatusCode.Created, new { environmentId = qa }, token);
            await ExpectAsync(admin, HttpMethod.Post, applicationUrl + "/environments", HttpStatusCode.Created, new { environmentId = prod }, token);
            await ExpectAsync(admin, HttpMethod.Post, applicationUrl + "/environments", HttpStatusCode.Conflict, new { environmentId = qa }, token);
            await ExpectAsync(admin, HttpMethod.Post, otherUrl + "/environments", HttpStatusCode.Created, new { environmentId = qa }, token);

            var details = await ReadAsync(admin, applicationUrl, token);
            var scopeId = details.GetProperty("scopes").EnumerateArray().Single(item => item.GetProperty("environmentId").GetInt64() == qa)
                .GetProperty("applicationEnvironmentId").GetInt64();
            var grants = $"/api/scopes/{scopeId}/grants";
            var services = $"/api/scopes/{scopeId}/services";
            var logs = $"/api/scopes/{scopeId}/logs";
            var serviceRequest = new { @namespace = "sample", name = "downstream" };
            await ExpectAsync(viewer, HttpMethod.Get, logs, HttpStatusCode.NotFound, null, token);
            await ExpectAsync(viewer, HttpMethod.Post, services, HttpStatusCode.Forbidden, serviceRequest, token);
            using (var created = await admin.PostAsJsonAsync(services, serviceRequest, token))
            {
                Assert.Equal(HttpStatusCode.Created, created.StatusCode);
                var registration = await created.Content.ReadFromJsonAsync<JsonElement>(token);
                var producerToken = registration.GetProperty("token").GetString();
                Assert.Equal(64, producerToken!.Length);
                var serviceId = registration.GetProperty("service").GetProperty("serviceRegistrationId").GetInt64();
                await using var serviceScope = factory.Services.CreateAsyncScope();
                var registry = serviceScope.ServiceProvider.GetRequiredService<IncidentPrism.Application.Telemetry.IServiceRegistry>();
                var hash = ProducerCredential.Hash(producerToken);
                Assert.Equal(serviceId, (await registry.ResolveProducerAsync(hash, token))?.Service.ServiceRegistrationId);
                await ExpectAsync(admin, HttpMethod.Put, $"{services}/{serviceId}", HttpStatusCode.NoContent, new { enabled = false }, token);
                Assert.Null(await registry.ResolveProducerAsync(hash, token));
            }
            await ExpectAsync(admin, HttpMethod.Post, services, HttpStatusCode.Conflict, serviceRequest, token);
            Assert.False((await ReadAsync(admin, services, token))[0].TryGetProperty("token", out _));
            var users = await ReadAsync(admin, "/api/access/users", token);
            var viewerId = users.EnumerateArray().Single(item => item.GetProperty("displayName").GetString() == "Test Viewer").GetProperty("userId").GetInt64();
            await ExpectAsync(viewer, HttpMethod.Get, "/api/access/users", HttpStatusCode.Forbidden, null, token);
            await ExpectAsync(admin, HttpMethod.Post, grants, HttpStatusCode.BadRequest, new { userId = viewerId, roleId = RegistryRoles.Admin }, token);
            await ExpectAsync(admin, HttpMethod.Post, grants, HttpStatusCode.NotFound, new { userId = long.MaxValue, roleId = RegistryRoles.Viewer }, token);
            var grant = new { userId = viewerId, roleId = RegistryRoles.Viewer };
            await ExpectAsync(admin, HttpMethod.Post, grants, HttpStatusCode.NoContent, grant, token);
            await ExpectAsync(admin, HttpMethod.Post, grants, HttpStatusCode.Conflict, grant, token);
            Assert.Single((await ReadAsync(admin, grants, token)).EnumerateArray());
            Assert.Single((await ReadAsync(viewer, applicationUrl, token)).GetProperty("scopes").EnumerateArray());
            Assert.Single((await ReadAsync(viewer, "/api/environments", token)).EnumerateArray());
            Assert.Single((await ReadAsync(viewer, services, token)).EnumerateArray());
            await ExpectAsync(viewer, HttpMethod.Get, logs + "?limit=101", HttpStatusCode.BadRequest, null, token);
            await ExpectAsync(viewer, HttpMethod.Get, logs, HttpStatusCode.ServiceUnavailable, null, token);
            await ExpectAsync(viewer, HttpMethod.Get, otherUrl, HttpStatusCode.NotFound, null, token);
            await ExpectAsync(admin, HttpMethod.Delete, $"{grants}/{viewerId}/{RegistryRoles.Viewer}", HttpStatusCode.NoContent, null, token);
            await ExpectAsync(viewer, HttpMethod.Get, applicationUrl, HttpStatusCode.NotFound, null, token);
            await ExpectAsync(viewer, HttpMethod.Get, logs, HttpStatusCode.NotFound, null, token);

            await ExpectAsync(admin, HttpMethod.Post, grants, HttpStatusCode.NoContent, grant, token);
            await ExpectAsync(admin, HttpMethod.Post, applicationUrl + "/archive", HttpStatusCode.NoContent, null, token);
            await ExpectAsync(admin, HttpMethod.Post, applicationUrl + "/archive", HttpStatusCode.NoContent, null, token);
            await ExpectAsync(viewer, HttpMethod.Get, applicationUrl, HttpStatusCode.NotFound, null, token);
            Assert.Equal(2, (await ReadAsync(admin, applicationUrl, token)).GetProperty("scopes").GetArrayLength());

            await using var inspection = factory.Services.CreateAsyncScope();
            var database = inspection.ServiceProvider.GetRequiredService<OpsPilotDbContext>();
            var operations = await database.Database.SqlQueryRaw<string>(
                "SELECT [Action] AS [Value] FROM dbo.AuditRecords ORDER BY AuditId").ToListAsync(token);
            Assert.Equal(new[]
            {
                "IdentityRegistered", "IdentityRegistered", "IdentityRegistered",
                "ApplicationRegistered", "ApplicationUpdated", "EnvironmentCreated", "EnvironmentCreated", "EnvironmentUpdated",
                "EnvironmentAssociated", "EnvironmentAssociated", "EnvironmentAssociated", "ServiceRegistered", "ServiceDisabled", "AccessGranted", "AccessRevoked",
                "AccessGranted", "ApplicationArchived"
            }, operations);

            // Force audit persistence to fail after EF has inserted an application and allocated its ID.
            await database.Database.ExecuteSqlRawAsync(
                "ALTER TABLE dbo.AuditRecords WITH NOCHECK ADD CONSTRAINT CK_TestRejectAudit CHECK ([Action] <> 'ApplicationRegistered' OR ResourceId < 0)", token);
            await ExpectAsync(admin, HttpMethod.Post, "/api/applications", HttpStatusCode.InternalServerError,
                new { slug = "rolled-back", displayName = "Rolled back" }, token);
            Assert.False(await database.Applications.AnyAsync(app => app.Slug == "rolled-back", token));
        }, token);
    }

    internal static WebApplicationFactory<Program> CreateFactory(string connection) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:OpsPilot"] = connection,
                ["Authentication:Oidc:Enabled"] = "false"
            }));
            builder.ConfigureServices(services => services.AddAuthentication(options =>
            {
                options.DefaultAuthenticateScheme = Scheme;
            }).AddScheme<AuthenticationSchemeOptions, TestAuthentication>(Scheme, _ => { }));
        });

    internal static HttpClient CreateClient(WebApplicationFactory<Program> factory, string? subject = null)
    {
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false, BaseAddress = new Uri("https://localhost")
        });
        if (subject is not null) client.DefaultRequestHeaders.Add("X-Test-Subject", subject);
        return client;
    }

    internal static async Task SetCsrfAsync(HttpClient client, CancellationToken token)
    {
        using var response = await client.GetAsync("/auth/session", token);
        response.EnsureSuccessStatusCode();
        var session = await response.Content.ReadFromJsonAsync<JsonElement>(token);
        var cookie = response.Headers.GetValues("Set-Cookie").Single(value => value.StartsWith("__Host-OpsPilot.Antiforgery="));
        Assert.Contains("secure", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase);
        client.DefaultRequestHeaders.Add("X-CSRF-TOKEN", session.GetProperty("csrfToken").GetString());
    }

    internal static async Task<JsonElement> ReadAsync(HttpClient client, string path, CancellationToken token) =>
        await client.GetFromJsonAsync<JsonElement>(path, token);

    internal static async Task ExpectAsync(HttpClient client, HttpMethod method, string path, HttpStatusCode expected, object? body, CancellationToken token)
    {
        using var request = new HttpRequestMessage(method, path);
        if (body is not null) request.Content = JsonContent.Create(body);
        using var response = await client.SendAsync(request, token);
        Assert.True(response.StatusCode == expected,
            $"Expected {(int)expected}, got {(int)response.StatusCode} for {method} {path}: {await response.Content.ReadAsStringAsync(token)}");
    }

    private sealed class TestAuthentication(IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger, UrlEncoder encoder) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var subject = Request.Headers["X-Test-Subject"].ToString();
            if (string.IsNullOrEmpty(subject)) return Task.FromResult(AuthenticateResult.NoResult());
            var identity = new ClaimsIdentity([
                new Claim("opspilot:issuer", Issuer), new Claim("sub", subject),
                new Claim(ClaimTypes.NameIdentifier, subject), new Claim(ClaimTypes.Role, "Admin")
            ], Scheme.Name);
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name)));
        }
    }
}
