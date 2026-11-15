using Microsoft.AspNetCore.Diagnostics;
using IncidentPrism.Application.Analysis;
using IncidentPrism.Application.Knowledge;
using IncidentPrism.Application.Incidents;
using IncidentPrism.Application.Registry;

namespace IncidentPrism.Api.Security;

internal sealed class RegistryExceptionHandler : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext context, Exception exception, CancellationToken cancellationToken)
    {
        var (status, detail) = exception switch
        {
            AnalysisRequestException error => (error.Status, error.Message),
            KnowledgeException error => (error.Status, error.Message),
            IncidentValidationException error => (400, error.Message),
            RegistryException { Failure: RegistryFailure.Forbidden } error => (403, error.Message),
            RegistryException { Failure: RegistryFailure.NotFound } error => (404, error.Message),
            RegistryException { Failure: RegistryFailure.Conflict } error => (409, error.Message),
            ArgumentException error when error.ParamName is "slug" or "code" or "displayName" or "roleId"
                or "applicationId" or "environmentId" => (400, error.Message),
            _ => (0, null)
        };
        if (status == 0)
        {
            return false;
        }

        await Results.Problem(detail, statusCode: status).ExecuteAsync(context);
        return true;
    }
}
