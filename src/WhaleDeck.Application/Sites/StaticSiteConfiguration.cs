using System.Globalization;
using System.Net;
using System.Net.Sockets;

namespace WhaleDeck.Application.Sites;

public sealed record SiteListener(string Address, int Port);

public sealed record WebsiteTransferLimits(int MaxConcurrentRequests, int DownloadKiBPerSecond)
{
    public void Validate()
    {
        if (MaxConcurrentRequests is < 0 or > 65535 || DownloadKiBPerSecond is < 0 or > 1048576)
            throw new ArgumentException("WEBSITE_TRANSFER_LIMITS_INVALID");
    }
}

public sealed record StaticSiteDefinition(Guid Id, IReadOnlyList<SiteListener> Listeners,
    IReadOnlyList<string> Hostnames, bool IsDefault = false)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool AllowHttp01 { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public WebsiteTransferLimits? TransferLimits { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public WebsiteHttpsRedirect? HttpsRedirect { get; init; }
}

/// <summary>
/// An immutable, validated complete static-site configuration. This does not grant permission
/// to publish a listener, resolve a filesystem path, or change a running server.
/// </summary>
public sealed class StaticSiteConfiguration
{
    public IReadOnlyList<StaticSiteDefinition> Sites { get; }

    private StaticSiteConfiguration(StaticSiteDefinition[] sites) => Sites = Array.AsReadOnly(sites);

    public static StaticSiteConfiguration Create(IReadOnlyList<StaticSiteDefinition> sites,
        IReadOnlyList<SiteListener> protectedListeners)
    {
        ArgumentNullException.ThrowIfNull(sites);
        ArgumentNullException.ThrowIfNull(protectedListeners);
        if (sites.Count > 512 || protectedListeners.Count > 128) throw Invalid();
        var reserved = protectedListeners.Select(NormalizeListener).ToArray();
        var normalized = new List<StaticSiteDefinition>();
        var ids = new HashSet<Guid>();
        long maximumRenderedCharacters = 1024;
        foreach (var site in sites)
        {
            if (site is null || site.Id == Guid.Empty || !ids.Add(site.Id) || site.Listeners is null ||
                site.Hostnames is null || site.Listeners.Count is < 1 or > 16 || site.Hostnames.Count > 32 ||
                (!site.IsDefault && site.Hostnames.Count == 0)) throw Invalid();
            site.TransferLimits?.Validate();
            site.HttpsRedirect?.Validate();
            var listeners = site.Listeners.Select(NormalizeListener).ToArray();
            var names = site.Hostnames.Select(NormalizeHostname).Order(StringComparer.Ordinal).ToArray();
            if (site.HttpsRedirect is { StatusCode: not 0 } target && !names.Contains(target.Hostname, StringComparer.Ordinal))
                throw new ArgumentException("WEBSITE_HTTPS_REDIRECT_INVALID");
            // ASCII names and generated paths make this a conservative bound for the include.
            maximumRenderedCharacters += listeners.Length * (1024L + names.Sum(name => name.Length + 1));
            if (maximumRenderedCharacters > 4 * 1024 * 1024) throw Invalid();
            if (listeners.Distinct().Count() != listeners.Length ||
                names.Distinct(StringComparer.Ordinal).Count() != names.Length) throw Invalid();
            foreach (var listener in listeners)
            {
                if (reserved.Any(other => Overlaps(listener, other))) throw Invalid();
                // A wildcard and a specific address must not compete for the same socket.
                if (listeners.Any(other => other != listener && Overlaps(listener, other))) throw Invalid();
                foreach (var previous in normalized)
                foreach (var other in previous.Listeners.Where(other => Overlaps(listener, other)))
                {
                    if (listener != other || site.IsDefault && previous.IsDefault ||
                        names.Intersect(previous.Hostnames, StringComparer.Ordinal).Any()) throw Invalid();
                }
            }
            normalized.Add(site with { Listeners = Array.AsReadOnly(listeners), Hostnames = Array.AsReadOnly(names) });
        }
        return new(normalized.OrderBy(site => site.Id).ToArray());
    }

    internal static bool SupportsHttp01(SiteListener listener) =>
        listener.Port == 80 && IPAddress.TryParse(listener.Address, out var address) && !IPAddress.IsLoopback(address);

    internal static SiteListener NormalizeListener(SiteListener value)
    {
        if (value is null || value.Port is < 1 or > 65535 || string.IsNullOrEmpty(value.Address) ||
            value.Address.Length > 45 || value.Address.Contains('%', StringComparison.Ordinal) ||
            !IPAddress.TryParse(value.Address, out var address) || address.IsIPv4MappedToIPv6 ||
            address.AddressFamily == AddressFamily.InterNetwork && address.ToString() != value.Address)
            throw Invalid();
        return new(address.ToString(), value.Port);
    }

    internal static string NormalizeHostname(string value)
    {
        if (string.IsNullOrEmpty(value) || value.Length > 254 || value != value.Trim() ||
            value.Any(char.IsControl) || value.Contains('%', StringComparison.Ordinal)) throw Invalid();
        // Hostnames are literal names only: no nginx regex, wildcard, variables, ports or paths.
        if (IPAddress.TryParse(value, out var address))
        {
            if (address.IsIPv4MappedToIPv6 ||
                address.AddressFamily == AddressFamily.InterNetwork && address.ToString() != value) throw Invalid();
            return address.AddressFamily == AddressFamily.InterNetworkV6 ? $"[{address}]" : address.ToString();
        }
        string ascii;
        try { ascii = new IdnMapping { UseStd3AsciiRules = true }.GetAscii(value).ToLowerInvariant(); }
        catch (ArgumentException) { throw Invalid(); }
        if (ascii.EndsWith('.')) ascii = ascii[..^1];
        if (ascii.Length is < 1 or > 253 || ascii.Split('.').Any(label =>
            label.Length is < 1 or > 63 || !char.IsAsciiLetterOrDigit(label[0]) ||
            !char.IsAsciiLetterOrDigit(label[^1]) || label.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '-')))
            throw Invalid();
        return ascii;
    }

    internal static bool Overlaps(SiteListener left, SiteListener right)
    {
        if (left.Port != right.Port) return false;
        var first = IPAddress.Parse(left.Address);
        var second = IPAddress.Parse(right.Address);
        // The renderer always sets ipv6only=on; IPv4 and IPv6 therefore remain separate sockets.
        return first.AddressFamily == second.AddressFamily &&
            (first.Equals(second) || IsAny(first) || IsAny(second));
    }

    private static bool IsAny(IPAddress value) => value.Equals(IPAddress.Any) || value.Equals(IPAddress.IPv6Any);
    private static ArgumentException Invalid() => new("Static site bindings are invalid, conflicting, or protected.");
}
