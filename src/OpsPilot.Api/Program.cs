using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using OpsPilot.Api.Configuration;
using OpsPilot.Api.Analysis;
using OpsPilot.Application.Analysis;
using OpsPilot.Application.Knowledge;
using OpsPilot.Infrastructure.Analysis;
using OpsPilot.Infrastructure.Knowledge;
using OpsPilot.Api.Health;
using OpsPilot.Api.Incidents;
using OpsPilot.Api.Security;
using OpsPilot.Api.Telemetry;
using OpsPilot.Application.Registry;
using OpsPilot.Application.Incidents;
using OpsPilot.Infrastructure.Persistence;

var builder = WebApplication.CreateBuilder(args);

builder.Logging.ClearProviders();
builder.Logging.AddJsonConsole();
builder.Services.AddControllersWithViews();
builder.Services.AddOpenApi();
builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<RegistryExceptionHandler>();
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
builder.Services.AddHttpsRedirection(options => options.HttpsPort = 443);
builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedProto;
    if (!builder.Environment.IsDevelopment())
    {
        options.KnownIPNetworks.Clear();
        options.KnownProxies.Clear();
        // A production reverse proxy must be explicitly trusted.
        options.KnownProxies.Add(System.Net.IPAddress.None);
        if (builder.Configuration["Hosting:TrustedProxy"] is { } proxy)
        {
            if (!System.Net.IPAddress.TryParse(proxy, out var address)
                || address.Equals(System.Net.IPAddress.Any) || address.Equals(System.Net.IPAddress.IPv6Any)
                || address.Equals(System.Net.IPAddress.None))
            {
                throw new InvalidOperationException("Hosting:TrustedProxy must be the address of the immediate reverse proxy.");
            }
            options.KnownProxies.Add(address);
        }
    }
});
builder.Services.AddHealthChecks();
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

app.UseExceptionHandler();
app.UseStatusCodePages();

if (!app.Environment.IsDevelopment())
{
    app.UseWhen(context => context.Request.Path != "/health/live", branch => branch.UseHttpsRedirection());
    app.UseHsts();
}

app.UseAuthentication();
app.UseAuthorization();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi().AllowAnonymous();
}

app.MapControllers();
app.MapGet("/health/live", async (HealthCheckService healthChecks, HttpContext context) =>
{
    // Liveness checks the process. Dependency checks belong on a readiness endpoint.
    var report = await healthChecks.CheckHealthAsync(_ => false, context.RequestAborted);
    context.Response.Headers.CacheControl = "no-store";
    return Results.Ok(new LivenessResponse(report.Status.ToString()));
})
    .WithName("GetLiveness")
    .AllowAnonymous()
    .WithTags("Health")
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
