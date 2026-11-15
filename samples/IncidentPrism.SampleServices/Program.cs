using System.Diagnostics;
using OpenTelemetry.Logs;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

var builder = WebApplication.CreateBuilder(args);
var service = builder.Configuration["SampleService"] ?? "upstream";
if (service is not ("upstream" or "downstream"))
    throw new InvalidOperationException("Set SampleService to upstream or downstream.");

var downstream = builder.Configuration["SampleDownstream"] ?? "http://127.0.0.1:5192";
builder.Services.AddHttpClient("downstream", client =>
{
    client.BaseAddress = new Uri(downstream);
    client.Timeout = TimeSpan.FromSeconds(1);
});
builder.Services.AddOpenTelemetry().ConfigureResource(resource => resource.AddService(service))
    .WithTracing(traces => traces.AddAspNetCoreInstrumentation().AddHttpClientInstrumentation().AddOtlpExporter());
builder.Logging.AddOpenTelemetry(options =>
{
    options.SetResourceBuilder(ResourceBuilder.CreateDefault().AddService(service));
    options.IncludeFormattedMessage = false;
    options.AddOtlpExporter();
});
builder.Logging.AddFilter<OpenTelemetryLoggerProvider>("Microsoft", LogLevel.None);
builder.Logging.AddFilter<OpenTelemetryLoggerProvider>("System.Net.Http", LogLevel.None);

var app = builder.Build();
app.MapGet("/work/{scenario}", async (string scenario, IHttpClientFactory clients, ILogger<Program> log, CancellationToken token) =>
{
    if (scenario is not ("success" or "failure" or "timeout" or "database" or "connection")) return Results.NotFound();
    var traceId = Activity.Current?.TraceId.ToString();
    try
    {
        if (service == "upstream")
        {
            using var client = clients.CreateClient("downstream");
            using var response = await client.GetAsync("/work/" + scenario, token);
            response.EnsureSuccessStatusCode();
        }
        else
        {
            if (scenario == "timeout") await Task.Delay(TimeSpan.FromSeconds(2), token);
            if (scenario == "failure") throw new InvalidOperationException("Synthetic downstream failure.");
            if (scenario == "database") throw new TimeoutException("Synthetic SQL command timeout.");
            if (scenario == "connection") throw new InvalidOperationException("Synthetic database connection failure.");
        }

        log.LogInformation("Completed {scenario}", scenario);
        return Results.Ok(new { scenario, traceId });
    }
    catch (Exception error) when (!token.IsCancellationRequested)
    {
        var type = error.GetType().FullName ?? "OtherException";
        Activity.Current?.SetStatus(ActivityStatusCode.Error);
        Activity.Current?.AddEvent(new ActivityEvent("exception", tags: new ActivityTagsCollection { { "exception.type", type } }));
        if (service == "downstream" && scenario is "failure" or "database" or "connection")
        {
            var failure = scenario switch
            {
                "failure" => "http-500", "database" => "sql-timeout", _ => "database-connection"
            };
            log.LogError("Failed {scenario}: {exception.type} {opspilot.failure} {opspilot.operation} {http.response.status_code}",
                scenario, type, failure, scenario == "failure" ? "work" : "primary-db", 500);
        }
        else
        {
            log.LogError("Failed {scenario}: {exception.type}", scenario, type);
        }
        return Results.Json(new { scenario, traceId }, statusCode: 500);
    }
});

app.Run();
