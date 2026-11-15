using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using IncidentPrism.Api.Security;
using IncidentPrism.Application.Access;

namespace IncidentPrism.Api.Controllers;

[ApiController]
[Route("auth")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class SessionController(IAuthenticationSchemeProvider schemes, ICurrentRegistryActor actor, IAntiforgery antiforgery,
    IWebHostEnvironment environment)
    : ControllerBase
{
    [HttpGet("session")]
    [AllowAnonymous]
    public async Task<ActionResult<SessionResponse>> GetSession(CancellationToken token)
    {
        var signedIn = User.Identity?.IsAuthenticated == true;
        var current = signedIn ? await actor.GetAsync(token) : null;
        var canSignIn = await schemes.GetSchemeAsync(OpenIdConnectDefaults.AuthenticationScheme) is not null;
        return new SessionResponse(signedIn, canSignIn, current?.DisplayName,
            current is not null, current?.IsAdmin == true,
            signedIn ? antiforgery.GetAndStoreTokens(HttpContext).RequestToken : null,
            environment.IsDevelopment() && current?.IsAdmin == true);
    }

    [HttpGet("login")]
    [ProducesResponseType(302)]
    [ProducesResponseType<ProblemDetails>(400)]
    [ProducesResponseType<ProblemDetails>(503)]
    [AllowAnonymous]
    public async Task<IActionResult> Login()
    {
        if (await schemes.GetSchemeAsync(OpenIdConnectDefaults.AuthenticationScheme) is null)
        {
            return Problem("Sign-in is not configured.", statusCode: 503);
        }

        if (!Request.IsHttps)
        {
            return Problem("Sign-in requires HTTPS.", statusCode: 400);
        }

        return Challenge(new AuthenticationProperties { RedirectUri = "/" }, OpenIdConnectDefaults.AuthenticationScheme);
    }

    [HttpPost("logout")]
    [ProducesResponseType(302)]
    [Authorize]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Logout()
    {
        var properties = new AuthenticationProperties { RedirectUri = "/" };
        if (await schemes.GetSchemeAsync(OpenIdConnectDefaults.AuthenticationScheme) is not null)
        {
            return SignOut(properties, CookieAuthenticationDefaults.AuthenticationScheme, OpenIdConnectDefaults.AuthenticationScheme);
        }

        await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        return LocalRedirect("/");
    }

    public sealed record SessionResponse(
        bool SignedIn, bool CanSignIn, string? DisplayName, bool CanReadRegistry, bool IsAdmin, string? CsrfToken,
        bool ApiDocumentationAvailable);
}
