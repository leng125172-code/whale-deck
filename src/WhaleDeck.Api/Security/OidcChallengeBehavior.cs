namespace WhaleDeck.Api.Security;

internal static class OidcChallengeBehavior
{
    public static string SelectChallengeScheme(HttpRequest request, string internalAuthority) =>
        ShouldReturnUnauthorized(request) ? Microsoft.AspNetCore.Authentication.Cookies.CookieAuthenticationDefaults.AuthenticationScheme :
        SelectNetwork(request, internalAuthority) == "internal" ? "AuthentikInternal" : "AuthentikExternal";

    public static string SelectNetwork(HttpRequest request, string internalAuthority) =>
        Uri.TryCreate(internalAuthority, UriKind.Absolute, out var authority) &&
        string.Equals(request.Host.Host.Trim('[', ']'), authority.IdnHost.Trim('[', ']'), StringComparison.OrdinalIgnoreCase)
            ? "internal" : "external";

    public static bool ShouldReturnUnauthorized(HttpRequest request) =>
        request.Path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase) &&
        !request.Path.StartsWithSegments("/api/v1/auth/login", StringComparison.OrdinalIgnoreCase);
}
