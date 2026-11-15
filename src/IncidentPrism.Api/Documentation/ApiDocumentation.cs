using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;
using IncidentPrism.Api.Security;

namespace IncidentPrism.Api.Documentation;

internal static partial class ApiDocumentation
{
    public static void Configure(OpenApiOptions options)
    {
        options.AddDocumentTransformer((document, _, _) =>
        {
            document.Info = new OpenApiInfo
            {
                Title = "IncidentPrism API",
                Version = "v1",
                Description = "REST API for IncidentPrism — Intelligent Observability & Incident Management. " +
                    "Use the signed-in browser session. Scoped operations enforce their existing roles and grants."
            };
            return Task.CompletedTask;
        });
        options.AddOperationTransformer((operation, context, _) =>
        {
            Describe(operation, context);
            return Task.CompletedTask;
        });
    }

    public static void UseInteractiveDocumentation(this WebApplication app)
    {
        app.MapOpenApi().RequireAuthorization(RegistrySecurity.AdminPolicy);
        app.UseWhen(context => context.Request.Path.StartsWithSegments("/swagger"), branch =>
        {
            branch.Use(async (context, next) =>
            {
                context.Response.Headers.CacheControl = "no-store";
                var authorization = context.RequestServices.GetRequiredService<IAuthorizationService>();
                if (!(await authorization.AuthorizeAsync(context.User, RegistrySecurity.AdminPolicy)).Succeeded)
                {
                    context.Response.StatusCode = context.User.Identity?.IsAuthenticated == true ? 403 : 401;
                    return;
                }

                context.Response.Headers.ContentSecurityPolicy = "default-src 'self'; script-src 'self'; style-src 'self' 'unsafe-inline'; " +
                    "img-src 'self' data:; object-src 'none'; base-uri 'none'; frame-ancestors 'none'; connect-src 'self'; form-action 'self'";
                if (HttpMethods.IsGet(context.Request.Method) && context.Request.Path.Equals("/swagger/incidentprism.js"))
                {
                    context.Response.ContentType = "text/javascript; charset=utf-8";
                    await using var script = Asset("incidentprism.js");
                    await script.CopyToAsync(context.Response.Body, context.RequestAborted);
                    return;
                }

                await next(context);
            });
            branch.UseSwaggerUI(options => options.IndexStream = () => Asset("index.html"));
        });
    }

    private static Stream Asset(string filename) =>
        typeof(ApiDocumentation).Assembly.GetManifestResourceStream($"IncidentPrism.Api.Documentation.Swagger.{filename}")!;

    private static void Describe(OpenApiOperation operation, OpenApiOperationTransformerContext context)
    {
        var action = context.Description.ActionDescriptor as ControllerActionDescriptor;
        var path = context.Description.RelativePath ?? "";
        var method = context.Description.HttpMethod ?? "";
        var metadata = context.Description.ActionDescriptor.EndpointMetadata;
        if (action is not null)
        {
            operation.Tags = new HashSet<OpenApiTagReference>
                { new(Group(action.ControllerName, action.ActionName, path)) };
            if (action.ControllerName == "Analysis" && action.ActionName is "List" or "RequestAnalysis")
                operation.Tags.Add(new OpenApiTagReference("AI Investigation"));
            operation.Summary ??= WordBoundary().Replace(action.ActionName, " ");
        }

        var policies = metadata.OfType<IAuthorizeData>().ToArray();
        if (policies.Length > 0 && !metadata.OfType<IAllowAnonymous>().Any())
        {
            var needsAdmin = policies.Any(policy => policy.Policy == RegistrySecurity.AdminPolicy);
            var scope = path.Contains("{scopeId", StringComparison.Ordinal);
            operation.Description = (needsAdmin ? "Requires an administrator session." : "Requires a signed-in browser session.") +
                (scope ? " The caller must have the access required for this application/environment scope." : "");
            AddResponse(operation, "401", "Sign in to continue.");
            AddResponse(operation, "403", "The current identity lacks the required permission.");
            if (scope || path.StartsWith("api/applications/{id", StringComparison.Ordinal))
                AddResponse(operation, "404", "The resource is missing or unavailable to the current identity.");

            if (method is "POST" or "PUT" or "PATCH" or "DELETE")
            {
                operation.Description += " X-CSRF-TOKEN is required. Swagger fetches a request token from the current session.";
                AddResponse(operation, "400", "Request input or antiforgery validation failed.");
            }
        }

        if (action?.ControllerName is "SqlLogs" && action.ActionName != "List" ||
            action?.ControllerName is "DataSources" && action.ActionName is not ("List" or "Profiles") ||
            action?.ControllerName is "Telemetry" && !path.Contains("/services", StringComparison.Ordinal))
            AddResponse(operation, "503", "The requested source or telemetry dependency is unavailable.");

        if (action?.ControllerName == "Telemetry" && action.ActionName == "Register")
            operation.Description += " Register services in the Telemetry console to receive the one-time producer credential.";
        if (action?.ControllerName == "Session" && action.ActionName is "Login" or "Logout")
            operation.Description += " Begin and end Keycloak sign-in from the browser console.";

        if (action?.ActionName == "RequestAnalysis" && action.ControllerName == "Analysis")
        {
            operation.Description += " Set investigation to true to queue a read-only investigation. Reuse the idempotency key when retrying the same request.";
            AddResponse(operation, "429", "The analysis request limit has been reached.");
            Example(operation, """{"idempotencyKey":"00000000-0000-4000-8000-000000000001","investigation":false}""");
        }
        else if (action?.ControllerName == "Registry")
        {
            switch (action.ActionName)
            {
                case "CreateApplication":
                    AddResponse(operation, "409", "An application with the same slug already exists.");
                    Example(operation, """{"slug":"sample-checkout","displayName":"Sample Checkout"}""");
                    break;
                case "CreateEnvironment":
                    AddResponse(operation, "409", "An environment with the same code already exists.");
                    Example(operation, """{"code":"sandbox","displayName":"Sandbox"}""");
                    break;
                case "AssociateEnvironment":
                    AddResponse(operation, "409", "The association already exists or the application is archived.");
                    break;
            }
        }
    }

    private static string Group(string controller, string action, string path) => controller switch
    {
        "Session" => "Authentication",
        "Registry" when path.StartsWith("api/access", StringComparison.Ordinal) || path.Contains("/grants", StringComparison.Ordinal) => "Access Grants",
        "Registry" when path.Contains("environments", StringComparison.Ordinal) => "Environments",
        "Registry" => "Applications",
        "Telemetry" when path.Contains("/services", StringComparison.Ordinal) => "Services",
        "Telemetry" => "Telemetry",
        "DataSources" or "SqlLogs" => "Data Sources",
        "Incidents" or "DetectionRules" => "Incidents",
        "Analysis" when action == "Tools" => "AI Investigation",
        "Analysis" => "AI Analysis",
        "Knowledge" => "Knowledge Base",
        _ => controller
    };

    private static void AddResponse(OpenApiOperation operation, string status, string description)
    {
        operation.Responses ??= new OpenApiResponses();
        operation.Responses.TryAdd(status, new OpenApiResponse { Description = description });
    }

    private static void Example(OpenApiOperation operation, string json)
    {
        if (operation.RequestBody?.Content?.TryGetValue("application/json", out var mediaType) == true)
            mediaType.Example = JsonNode.Parse(json);
    }

    [GeneratedRegex("(?<=[a-z])(?=[A-Z])")]
    private static partial Regex WordBoundary();
}
