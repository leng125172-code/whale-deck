using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using WhaleDeck.Api.Options;
using WhaleDeck.Api.Security;
using WhaleDeck.Application.Abstractions;
using WhaleDeck.Application.Services;

namespace WhaleDeck.Api.Controllers;

[ApiController]
[Route("api/v1/auth")]
public sealed class AuthController(IIdentityDirectory identityDirectory, IAntiforgery antiforgery) : ControllerBase
{
    [AllowAnonymous]
    [HttpGet("login")]
    public IActionResult Login([FromServices] IOptions<OidcSettings> settings, [FromQuery] string returnUrl = "/")
    {
        var safeReturnUrl = Url.IsLocalUrl(returnUrl) ? returnUrl : "/";
        if (User.Identity?.IsAuthenticated == true) return LocalRedirect(safeReturnUrl);
        var network = OidcChallengeBehavior.SelectNetwork(Request, settings.Value.Internal.Authority, settings.Value.Internal.PanelOrigin);
        // Callback-scoped cookies are not sent to /api/v1/auth/login. Visit a
        // path beneath the callback first so old interrupted-login cookies can
        // be removed before creating a fresh OIDC challenge.
        return Redirect($"/signin-oidc/{network}/prepare?returnUrl={Uri.EscapeDataString(safeReturnUrl)}");
    }

    [AllowAnonymous]
    [HttpGet("/signin-oidc/{network}/prepare")]
    public IActionResult PrepareLogin(string network, [FromQuery] string returnUrl = "/")
    {
        if (network is not ("internal" or "external")) return NotFound();
        var safeReturnUrl = Url.IsLocalUrl(returnUrl) ? returnUrl : "/";
        OidcTransientCookieCleanup.Apply(Request, Response, $"/signin-oidc/{network}");
        return Challenge(new AuthenticationProperties { RedirectUri = safeReturnUrl },
            network == "internal" ? "AuthentikInternal" : "AuthentikExternal");
    }

    [HttpPost("logout")]
    public IActionResult Logout()
    {
        var scheme = User.FindFirst("whaledeck:oidc-scheme")?.Value;
        if (scheme is not ("AuthentikInternal" or "AuthentikExternal")) scheme = "AuthentikExternal";
        return SignOut(new AuthenticationProperties { RedirectUri = "/login" }, CookieAuthenticationDefaults.AuthenticationScheme, scheme);
    }

    [HttpGet("csrf")]
    public IActionResult Csrf()
    {
        var tokens = antiforgery.GetAndStoreTokens(HttpContext);
        Response.Headers.CacheControl = "no-store";
        return Ok(new { headerName = tokens.HeaderName, formFieldName = tokens.FormFieldName, token = tokens.RequestToken });
    }

    [HttpGet("me")]
    public async Task<IActionResult> Me([FromServices] TavernAccessPolicy tavern, CancellationToken cancellationToken)
    {
        var subject = User.RequireSubject();
        var groups = User.FindAll("groups").Select(item => item.Value).ToArray();
        var current = await identityDirectory.ResolveCurrentAsync(subject, User.Identity?.Name, groups, cancellationToken);
        return Ok(current with { CanUseTavern = tavern.Allows(current.Groups) });
    }
}
