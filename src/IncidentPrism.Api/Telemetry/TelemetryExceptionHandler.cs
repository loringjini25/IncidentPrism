using Microsoft.AspNetCore.Diagnostics;
using IncidentPrism.Application.Telemetry;

namespace IncidentPrism.Api.Telemetry;

internal sealed class TelemetryExceptionHandler : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext context, Exception exception, CancellationToken cancellationToken)
    {
        var response = exception switch
        {
            TelemetryValidationException validation => Results.Problem(validation.Message, statusCode: 400),
            TelemetryUnavailableException => Results.Problem("Telemetry storage is unavailable. Retry shortly.", statusCode: 503),
            SqlLogUnavailableException unavailable => Results.Problem(unavailable.Category, statusCode: 503),
            ArgumentException argument when argument.ParamName is "serviceNamespace" or "name" =>
                Results.Problem("Use a service namespace and name of 1 to 64 letters, digits or single hyphens.", statusCode: 400),
            _ => null
        };
        if (response is null) return false;
        await response.ExecuteAsync(context);
        return true;
    }
}
