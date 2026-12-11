using System.Net;
using WhaleDeck.Api.Options;

namespace WhaleDeck.Api.Security;

internal static class OidcBrowserAddress
{
    public static bool IsValidAuthority(string? value) => value is not null &&
        value.Length <= 512 && IsValidIdentityAddress(value) && new Uri(value).Query.Length == 0;

    public static bool IsValidPanelOrigin(string value) => IsValidAuthority(value) && new Uri(value).AbsolutePath == "/";

    private static bool IsValidIdentityAddress(string value) => value.Length is > 0 and <= 2048 &&
        !value.Any(char.IsWhiteSpace) && !value.Contains('\\') &&
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" &&
        uri.Port > 0 && uri.UserInfo.Length == 0 && uri.Fragment.Length == 0 &&
        IsConcreteHost(uri.IdnHost);

    public static string IncludeConfiguredHosts(string? allowedHosts, OidcSettings settings)
    {
        var hosts = (allowedHosts ?? string.Empty).Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var endpoint in new[] { settings.Internal, settings.External })
        {
            if (!IsValidAuthority(endpoint.Authority))
                throw new InvalidOperationException("OIDC requires valid configured identity addresses.");
            hosts.Add(new Uri(endpoint.Authority).Host);
            if (!string.IsNullOrEmpty(endpoint.PanelOrigin))
            {
                if (!IsValidPanelOrigin(endpoint.PanelOrigin))
                    throw new InvalidOperationException("OIDC requires valid configured panel origins.");
                hosts.Add(new Uri(endpoint.PanelOrigin).Host);
            }
        }
        return string.Join(';', hosts.Order(StringComparer.OrdinalIgnoreCase));
    }

    public static string Resolve(HttpRequest request, string issuerAddress, string approvedAuthority, string? allowedHosts)
    {
        if (!IsValidAuthority(approvedAuthority) || !IsValidIdentityAddress(issuerAddress))
            throw new InvalidOperationException("OIDC requires valid configured identity addresses.");
        var approved = new Uri(approvedAuthority);
        var destination = new Uri(issuerAddress);
        if (destination.Scheme != approved.Scheme || destination.IdnHost != approved.IdnHost || destination.Port != approved.Port)
            throw new InvalidOperationException("OIDC discovery returned an unapproved identity origin.");

        var host = request.Host.Host.Trim('[', ']');
        if (!IsConcreteHost(host)) throw new InvalidOperationException("OIDC requires an approved panel host.");
        var identityUsesIp = IPAddress.TryParse(approved.IdnHost.Trim('[', ']'), out _);
        if (IPAddress.TryParse(host, out _))
        {
            // Preserve physical/USB address access. The configured authority
            // remains the backchannel and token issuer; only the browser host
            // changes, with the configured identity port retained.
            return identityUsesIp ? new UriBuilder(destination) { Host = host, Port = approved.Port }.Uri.AbsoluteUri : destination.AbsoluteUri;
        }
        if (string.Equals(host, approved.IdnHost, StringComparison.OrdinalIgnoreCase)) return destination.AbsoluteUri;
        var trusted = (allowedHosts ?? string.Empty).Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (!trusted.Any(item => string.Equals(item.Trim('[', ']'), host, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("OIDC requires an approved panel host.");
        // Retain same-host mDNS access to an IP-configured instance. A panel
        // domain may also use a separate configured identity domain; never
        // guess an identity service on that panel domain.
        return identityUsesIp ? new UriBuilder(destination) { Host = host, Port = approved.Port }.Uri.AbsoluteUri : destination.AbsoluteUri;
    }

    private static bool IsConcreteHost(string host)
    {
        host = host.Trim('[', ']');
        if (host.Length is < 1 or > 253 || host.Contains('%') || host.EndsWith('.')) return false;
        if (IPAddress.TryParse(host, out var address))
            return !address.Equals(IPAddress.Any) && !address.Equals(IPAddress.IPv6Any);
        return Uri.CheckHostName(host) == UriHostNameType.Dns;
    }
}
