namespace WhaleDeck.Api.Security;

internal static class OidcChallengeBehavior
{
    public static string SelectChallengeScheme(HttpRequest request, string internalAuthority, string? internalPanelOrigin = null) =>
        ShouldReturnUnauthorized(request) ? Microsoft.AspNetCore.Authentication.Cookies.CookieAuthenticationDefaults.AuthenticationScheme :
        SelectNetwork(request, internalAuthority, internalPanelOrigin) == "internal" ? "AuthentikInternal" : "AuthentikExternal";

    public static string SelectNetwork(HttpRequest request, string internalAuthority, string? internalPanelOrigin = null)
    {
        var explicitPanel = !string.IsNullOrEmpty(internalPanelOrigin);
        if (!Uri.TryCreate(explicitPanel ? internalPanelOrigin : internalAuthority, UriKind.Absolute, out var configured) ||
            !string.Equals(request.Host.Host.Trim('[', ']'), configured.IdnHost.Trim('[', ']'), StringComparison.OrdinalIgnoreCase))
            return "external";
        return !explicitPanel || (request.Scheme == configured.Scheme &&
            (request.Host.Port ?? (request.IsHttps ? 443 : 80)) == configured.Port) ? "internal" : "external";
    }

    public static bool ShouldReturnUnauthorized(HttpRequest request) =>
        request.Path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase) &&
        !request.Path.StartsWithSegments("/api/v1/auth/login", StringComparison.OrdinalIgnoreCase);
}
