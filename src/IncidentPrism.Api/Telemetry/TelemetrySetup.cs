using System.Globalization;
using System.Threading.RateLimiting;
using Microsoft.Extensions.Options;
using OpenTelemetry.Logs;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using IncidentPrism.Application.Telemetry;
using IncidentPrism.Infrastructure.Telemetry;

namespace IncidentPrism.Api.Telemetry;

public sealed class CollectorSettings
{
    public string? Url { get; set; }
    public string? Token { get; set; }
}

internal static class TelemetrySetup
{
    public static void AddTelemetry(this WebApplicationBuilder builder)
    {
        var privateTransport = builder.Configuration.GetValue<bool>("Telemetry:PrivateTransport");
        builder.Services.AddScoped<TelemetryExplorer>();
        builder.Services.AddScoped<ITelemetryStore, SeqTelemetryStore>();
        builder.Services.AddOptions<SeqSettings>().BindConfiguration("Telemetry:Seq")
            .Validate(settings => string.IsNullOrWhiteSpace(settings.Url) == string.IsNullOrWhiteSpace(settings.ReadKey)
                && (settings.Url is null || SeqSettings.ValidEndpoint(settings.Url, privateTransport ? "seq" : null)), "Set a valid Seq URL and read key together.")
            .ValidateOnStart();
        builder.Services.AddOptions<CollectorSettings>().BindConfiguration("Telemetry:Collector")
            .Validate(settings => string.IsNullOrWhiteSpace(settings.Url) == string.IsNullOrWhiteSpace(settings.Token)
                && (settings.Url is null || SeqSettings.ValidEndpoint(settings.Url, privateTransport ? "collector" : null))
                && (settings.Token is null || (settings.Token.Length == 64 && settings.Token.All(Uri.IsHexDigit))),
                "Set a valid Collector URL and a 64-character hexadecimal relay credential together.")
            .ValidateOnStart();
        builder.Services.AddHttpClient("collector", (services, client) =>
        {
            var settings = services.GetRequiredService<IOptions<CollectorSettings>>().Value;
            if (settings.Url is not null) client.BaseAddress = new Uri(settings.Url.TrimEnd('/') + "/");
            client.Timeout = TimeSpan.FromSeconds(5);
        }).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false })
            .RedactLoggedHeaders(_ => true);
        builder.Services.AddSingleton<ProducerLimits>();
        builder.Services.AddSingleton<CollectorRelay>();
        builder.Services.AddSingleton<ISqlLogReader>(_ => new SqlApplicationLogReader(
            builder.Configuration.GetConnectionString("SlNewLogs"),
            builder.Configuration.GetSection("SqlLogs:ApprovedEvents").Get<Dictionary<string, string>>()));
        builder.Services.AddSingleton<ISqlLogProfiles, SqlLogProfileCatalog>();
        builder.Services.AddHostedService<SqlLogWorker>();
        builder.Services.AddExceptionHandler<TelemetryExceptionHandler>();

        if (!builder.Configuration.GetValue<bool>("Telemetry:InstrumentApi")) return;
        builder.Services.AddOpenTelemetry().ConfigureResource(resource => resource.AddService("opspilot-api"))
            .WithTracing(traces => traces.AddAspNetCoreInstrumentation(options =>
            {
                options.Filter = context => !context.Request.Path.StartsWithSegments("/otlp")
                    && !context.Request.Path.StartsWithSegments("/health")
                    && !context.Request.Path.StartsWithSegments("/auth")
                    && !context.Request.Path.StartsWithSegments("/signin-oidc");
            }).AddHttpClientInstrumentation(options =>
            {
                var configured = builder.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"];
                options.FilterHttpRequestMessage = request => request.RequestUri is { } uri
                    && (configured is null || !uri.AbsoluteUri.StartsWith(configured, StringComparison.Ordinal))
                    && !uri.AbsolutePath.StartsWith("/v1/", StringComparison.Ordinal)
                    && !uri.AbsolutePath.Contains("/protocol/openid-connect", StringComparison.Ordinal);
            }).AddOtlpExporter());
        builder.Logging.AddOpenTelemetry(options =>
        {
            options.SetResourceBuilder(ResourceBuilder.CreateDefault().AddService("opspilot-api"));
            options.IncludeFormattedMessage = false;
            options.AddOtlpExporter();
        });
        builder.Logging.AddFilter<OpenTelemetryLoggerProvider>("Microsoft.AspNetCore", LogLevel.Warning);
        builder.Logging.AddFilter<OpenTelemetryLoggerProvider>("Microsoft.EntityFrameworkCore", LogLevel.None);
        builder.Logging.AddFilter<OpenTelemetryLoggerProvider>("System.Net.Http.HttpClient.collector", LogLevel.None);
    }
}

public sealed class ProducerLimits : IDisposable
{
    public ConcurrencyLimiter ConcurrentRequests { get; } = new(new ConcurrencyLimiterOptions
    {
        PermitLimit = 32, QueueLimit = 0
    });

    public FixedWindowRateLimiter Ingress { get; } = new(new FixedWindowRateLimiterOptions
    {
        PermitLimit = 240, Window = TimeSpan.FromSeconds(10), QueueLimit = 0, AutoReplenishment = true
    });

    public PartitionedRateLimiter<long> PerService { get; } = PartitionedRateLimiter.Create<long, string>(id =>
        RateLimitPartition.GetFixedWindowLimiter(id.ToString(CultureInfo.InvariantCulture), _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = 30, Window = TimeSpan.FromSeconds(10), QueueLimit = 0
        }));

    public void Dispose()
    {
        Ingress.Dispose();
        ConcurrentRequests.Dispose();
        PerService.Dispose();
    }
}
