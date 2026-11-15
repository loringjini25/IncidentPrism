using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using IncidentPrism.Api.Configuration;
using IncidentPrism.Api.Documentation;
using IncidentPrism.Api.Analysis;
using IncidentPrism.Application.Analysis;
using IncidentPrism.Application.Knowledge;
using IncidentPrism.Infrastructure.Analysis;
using IncidentPrism.Infrastructure.Knowledge;
using IncidentPrism.Api.Health;
using IncidentPrism.Api.Incidents;
using IncidentPrism.Api.Security;
using IncidentPrism.Api.Telemetry;
using IncidentPrism.Application.Registry;
using IncidentPrism.Application.Incidents;
using IncidentPrism.Infrastructure.Persistence;

var builder = WebApplication.CreateBuilder(args);
builder.AddWindowsLocalProfile();
if (builder.Configuration["SqlLogs:ProfilesFile"] is { Length: > 0 } sqlProfilesFile)
    builder.Configuration.AddJsonFile(sqlProfilesFile, optional: false, reloadOnChange: true);

builder.Logging.ClearProviders();
builder.Logging.AddJsonConsole();
builder.Services.AddControllersWithViews();
builder.Services.AddOpenApi(ApiDocumentation.Configure);
builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<RegistryExceptionHandler>();
builder.AddDeploymentSettings();
builder.AddRegistrySecurity();
builder.AddTelemetry();
builder.Services.AddSingleton(builder.Configuration.GetSection("Knowledge").Get<KnowledgeSettings>() ?? new());
builder.Services.AddSingleton<IKnowledgeEmbedding, LocalKnowledgeEmbedding>();
builder.Services.AddScoped<KnowledgeManagement>();
var analysis = builder.Configuration.GetSection("Analysis").Get<AnalysisSettings>() ?? new();
builder.Services.AddSingleton(analysis);
builder.Services.AddSingleton<IAnalysisProvider>(_ => analysis.Provider == "openai"
    ? new OpenAiAnalysisProvider(analysis, builder.Configuration["Analysis:OpenAiApiKey"] ?? builder.Configuration["OPENAI_API_KEY"])
    : new FixtureAnalysisProvider(analysis));
builder.Services.AddScoped<AnalysisManagement>();
builder.Services.AddScoped<AnalysisEvidence>();
builder.Services.AddSingleton<IInvestigationProvider>(services =>
    services.GetRequiredService<IAnalysisProvider>() as IInvestigationProvider ?? new FixtureInvestigationProvider());
builder.Services.AddScoped<InvestigationDiagnostics>();
builder.Services.AddScoped<InvestigationWorkflow>();
builder.Services.AddHostedService<AnalysisWorker>();
builder.Services.Configure<DetectionSettings>(builder.Configuration.GetSection("Detection"));
builder.Services.AddScoped<IncidentManagement>();
builder.Services.AddScoped<DetectionEvaluator>();
builder.Services.AddSingleton<DetectionMonitor>();
builder.Services.AddHostedService<DetectionWorker>();
builder.Services.AddHealthChecks();
builder.Services.AddSingleton<OperationsState>();
builder.Services.AddOptions<OperationsSettings>().BindConfiguration("Operations")
    .Validate(settings => OperationsMonitor.ValidProbe(settings.CollectorHealth, "collector") &&
        OperationsMonitor.ValidProbe(settings.CollectorMetrics, "collector"), "Configure valid Collector probe endpoints.")
    .ValidateOnStart();
builder.Services.AddHttpClient("operations", client => client.Timeout = TimeSpan.FromSeconds(3))
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false })
    .RedactLoggedHeaders(_ => true);
builder.Services.AddHostedService<OperationsMonitor>();
builder.Services.AddScoped<ApplicationRegistry>();
builder.Services.AddOpsPilotPersistence(builder.Configuration);
builder.Services.AddOptions<OpsPilotOptions>()
    .BindConfiguration(OpsPilotOptions.SectionName)
    .Validate(OpsPilotOptions.HasValidServiceName, OpsPilotOptions.ServiceNameValidationMessage)
    .ValidateOnStart();

var app = builder.Build();

if (app.Environment.IsDevelopment() || app.Configuration["Hosting:TrustedProxy"] is not null)
{
    app.UseForwardedHeaders();
}

app.UseDeploymentHeaders();
app.UseExceptionHandler();
app.UseStatusCodePages();

if (!app.Environment.IsDevelopment())
{
    app.UseWhen(context => context.Request.Path != "/health/live", branch => branch.UseHttpsRedirection());
    app.UseHsts();
}

app.UseDefaultFiles();
app.UseStaticFiles();
app.UseAuthentication();
app.UseAuthorization();

if (app.Environment.IsDevelopment())
{
    app.UseInteractiveDocumentation();
}

app.MapControllers();
app.MapGet("/health/ready", (OperationsState operations, IOptions<OperationsSettings> settings, TimeProvider clock, HttpContext context) =>
{
    context.Response.Headers.CacheControl = "no-store";
    var snapshot = operations.Snapshot;
    var ready = settings.Value.Enabled && snapshot.Ready &&
        snapshot.CheckedUtc >= clock.GetUtcNow().AddSeconds(-Math.Clamp(settings.Value.IntervalSeconds, 5, 120) * 3);
    return Results.Json(new LivenessResponse(ready ? "Ready" : "Unavailable"), statusCode: ready ? 200 : 503);
}).AllowAnonymous().WithTags("Operations").WithSummary("Check dependency readiness")
    .Produces<LivenessResponse>().Produces<LivenessResponse>(503);
app.MapGet("/api/operations", (OperationsState operations, HttpContext context) =>
{
    context.Response.Headers.CacheControl = "no-store";
    return operations.Snapshot;
}).RequireAuthorization(RegistrySecurity.AdminPolicy).WithTags("Operations").WithSummary("Read operational status")
    .Produces<OperationsSnapshot>();
app.MapGet("/health/live", async (HealthCheckService healthChecks, HttpContext context) =>
{
    // Liveness checks the process. Dependency checks belong on a readiness endpoint.
    var report = await healthChecks.CheckHealthAsync(_ => false, context.RequestAborted);
    context.Response.Headers.CacheControl = "no-store";
    return Results.Ok(new LivenessResponse(report.Status.ToString()));
})
    .WithName("GetLiveness")
    .AllowAnonymous()
    .WithTags("Operations")
    .WithSummary("Check process liveness")
    .Produces<LivenessResponse>();

app.Lifetime.ApplicationStarted.Register(() =>
{
    var options = app.Services.GetRequiredService<IOptions<OpsPilotOptions>>().Value;
    app.Logger.LogInformation(
        "Started {ServiceName} in {EnvironmentName}",
        options.ServiceName,
        app.Environment.EnvironmentName);
});

app.Run();

public partial class Program;
