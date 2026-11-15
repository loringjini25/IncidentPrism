using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Authorization;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using IncidentPrism.Application.Access;
using IncidentPrism.Application.Registry;

namespace IncidentPrism.Api.Security;

internal static class RegistrySecurity
{
    public const string AdminPolicy = "PlatformAdministration";
    public const string RegistryPolicy = "RegistryRead";
    private const string IssuerClaim = "opspilot:issuer";

    public static void AddRegistrySecurity(this WebApplicationBuilder builder)
    {
        var oidc = builder.Configuration.GetSection("Authentication:Oidc");
        var enabled = oidc.GetValue<bool>("Enabled");
        var development = builder.Environment.IsDevelopment();
        var authentication = builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
            .AddCookie(options =>
            {
                options.Cookie.Name = "__Host-OpsPilot.Session";
                options.Cookie.Path = "/";
                options.Cookie.HttpOnly = true;
                options.Cookie.SameSite = SameSiteMode.Lax;
                options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
                options.ExpireTimeSpan = TimeSpan.FromHours(1);
                options.SlidingExpiration = false;
                options.Events.OnRedirectToLogin = context =>
                {
                    context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                    return Task.CompletedTask;
                };
                options.Events.OnRedirectToAccessDenied = context =>
                {
                    context.Response.StatusCode = StatusCodes.Status403Forbidden;
                    return Task.CompletedTask;
                };
            });

        if (enabled)
        {
            var authority = oidc["Authority"];
            var clientId = oidc["ClientId"];
            var secret = oidc["ClientSecret"];
            if (!Uri.TryCreate(authority, UriKind.Absolute, out var issuer)
                || (issuer.Scheme != "https" && !(development && issuer.Scheme == "http" && issuer.IsLoopback))
                || issuer.UserInfo.Length != 0 || issuer.Query.Length != 0 || issuer.Fragment.Length != 0
                || string.IsNullOrWhiteSpace(clientId) || string.IsNullOrWhiteSpace(secret))
            {
                throw new InvalidOperationException("Configure a valid OIDC authority, client ID, and client secret before enabling sign-in.");
            }

            authentication.AddOpenIdConnect(options =>
            {
                options.Authority = authority;
                options.ClientId = clientId;
                options.ClientSecret = secret;
                options.RequireHttpsMetadata = issuer.Scheme == "https";
                options.ResponseType = OpenIdConnectResponseType.Code;
                options.UsePkce = true;
                options.MapInboundClaims = false;
                options.SaveTokens = false;
                options.UseTokenLifetime = true;
                options.Scope.Clear();
                options.Scope.Add("openid");
                options.Scope.Add("profile");
                options.CallbackPath = "/signin-oidc";
                options.SignedOutCallbackPath = "/signout-callback-oidc";
                options.RemoteSignOutPath = "/signout-oidc";
                options.SignedOutRedirectUri = "/";
                options.TokenValidationParameters.ValidateIssuer = true;
                options.TokenValidationParameters.ValidateAudience = true;
                options.TokenValidationParameters.ValidAudience = clientId;
                options.TokenValidationParameters.ValidateLifetime = true;
                options.TokenValidationParameters.RequireExpirationTime = true;
                options.TokenValidationParameters.ClockSkew = TimeSpan.FromMinutes(1);
                options.Events.OnTokenValidated = context =>
                {
                    var principal = context.Principal;
                    var subject = principal?.FindFirstValue("sub");
                    var tokenIssuer = context.SecurityToken.Issuer;
                    if (principal is null || !ExternalIdentity.IsValid(subject) || !ExternalIdentity.IsValid(tokenIssuer))
                    {
                        context.Fail("The identity provider returned an invalid identity.");
                        return Task.CompletedTask;
                    }

                    // Keep only claims required by the session and antiforgery identity binding.
                    var identity = new ClaimsIdentity(context.Scheme.Name, ClaimTypes.Name, ClaimTypes.Role);
                    identity.AddClaim(new Claim("sub", subject!));
                    identity.AddClaim(new Claim(IssuerClaim, tokenIssuer));
                    identity.AddClaim(new Claim(ClaimTypes.NameIdentifier, tokenIssuer + "\n" + subject));
                    var name = principal.FindFirstValue("name")
                        ?? principal.FindFirstValue("preferred_username");
                    if (!string.IsNullOrWhiteSpace(name))
                    {
                        identity.AddClaim(new Claim(ClaimTypes.Name, name.Length > 200 ? name[..200] : name));
                    }
                    foreach (var claimType in new[] { "sid", "iss" })
                    {
                        if (principal.FindFirst(claimType) is { } claim)
                        {
                            identity.AddClaim(claim);
                        }
                    }

                    context.Principal = new ClaimsPrincipal(identity);
                    return Task.CompletedTask;
                };
                options.Events.OnTicketReceived = context =>
                {
                    // This event runs after the OIDC protocol validation has completed.
                    var identity = ReadIdentity(context.Principal);
                    if (identity is null)
                    {
                        context.Fail("The identity provider returned an invalid identity.");
                        return Task.CompletedTask;
                    }

                    var sessionLimit = TimeProvider.System.GetUtcNow().AddHours(1);
                    if (context.Properties is { } properties
                        && (properties.ExpiresUtc is null || properties.ExpiresUtc > sessionLimit))
                    {
                        properties.ExpiresUtc = sessionLimit;
                    }

                    return context.HttpContext.RequestServices.GetRequiredService<IRegistryIdentityStore>()
                        .RegisterSignInAsync(identity, context.Principal!.Identity?.Name, context.HttpContext.RequestAborted);
                };
                options.Events.OnRedirectToIdentityProviderForSignOut = context =>
                {
                    context.ProtocolMessage.ClientId = clientId;
                    return Task.CompletedTask;
                };
                options.Events.OnRedirectToIdentityProvider = context =>
                {
                    context.ProtocolMessage.ResponseMode = OpenIdConnectResponseMode.FormPost;
                    return Task.CompletedTask;
                };
                options.Events.OnRemoteFailure = context =>
                {
                    context.HandleResponse();
                    return Results.Problem("Sign-in could not be completed.", statusCode: 502).ExecuteAsync(context.HttpContext);
                };
            });
        }

        builder.Services.AddAntiforgery(options =>
        {
            options.HeaderName = "X-CSRF-TOKEN";
            options.Cookie.Name = "__Host-OpsPilot.Antiforgery";
            options.Cookie.Path = "/";
            options.Cookie.HttpOnly = true;
            options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
            options.Cookie.SameSite = SameSiteMode.Strict;
        });
        builder.Services.AddHttpContextAccessor();
        builder.Services.AddScoped<ICurrentRegistryActor, HttpRegistryActor>();
        builder.Services.AddScoped<IAuthorizationHandler, RegistryPolicyHandler>();
        builder.Services.AddScoped<RegistryManagement>();
        builder.Services.AddAuthorization(options =>
        {
            options.FallbackPolicy = new AuthorizationPolicyBuilder()
                .AddRequirements(new RegistryRequirement(true, AllowUnmatchedRoute: true)).Build();
            options.AddPolicy(RegistryPolicy, policy => policy.RequireAuthenticatedUser().AddRequirements(new RegistryRequirement(false)));
            options.AddPolicy(AdminPolicy, policy => policy.RequireAuthenticatedUser().AddRequirements(new RegistryRequirement(true)));
        });
    }

    public static ExternalIdentity? ReadIdentity(ClaimsPrincipal? principal)
    {
        var issuer = principal?.FindFirstValue(IssuerClaim);
        var subject = principal?.FindFirstValue("sub");
        return principal?.Identity?.IsAuthenticated == true && ExternalIdentity.IsValid(issuer) && ExternalIdentity.IsValid(subject)
            ? new ExternalIdentity(issuer!, subject!)
            : null;
    }

    private sealed class HttpRegistryActor(IHttpContextAccessor accessor, IRegistryIdentityStore store) : ICurrentRegistryActor
    {
        private Task<RegistryActor?>? actor;

        public Task<RegistryActor?> GetAsync(CancellationToken cancellationToken) =>
            actor ??= ReadIdentity(accessor.HttpContext?.User) is { } identity
                ? store.FindActorAsync(identity, cancellationToken)
                : Task.FromResult<RegistryActor?>(null);
    }

    private sealed record RegistryRequirement(bool Admin, bool AllowUnmatchedRoute = false) : IAuthorizationRequirement;

    private sealed class RegistryPolicyHandler(ICurrentRegistryActor currentActor)
        : AuthorizationHandler<RegistryRequirement>
    {
        protected override async Task HandleRequirementAsync(AuthorizationHandlerContext context, RegistryRequirement requirement)
        {
            var http = context.Resource as HttpContext;
            if (requirement.AllowUnmatchedRoute && http is not null && http.GetEndpoint() is null)
            {
                context.Succeed(requirement);
                return;
            }

            var token = http?.RequestAborted ?? CancellationToken.None;
            var actor = await currentActor.GetAsync(token);
            if (actor is not null && (!requirement.Admin || actor.IsAdmin))
            {
                context.Succeed(requirement);
            }
        }
    }
}
