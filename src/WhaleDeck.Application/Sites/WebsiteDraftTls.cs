using System.Globalization;

namespace WhaleDeck.Application.Sites;

public sealed record WebsiteDraftTlsChange(Guid CertificateId, long CertificateVersion, IReadOnlyList<SiteListener> Listeners);
public sealed record WebsiteDraftTlsSnapshot(Guid CertificateId, long CertificateVersion, string PublicSha256,
    IReadOnlyList<SiteListener> Listeners);

/// <summary>Public fixed-revision selection only; contains neither a key nor deployment authority.</summary>
public static class WebsiteDraftTls
{
    public static WebsiteDraftTlsChange Normalize(WebsiteDraftTlsChange value, StaticSiteDefinition routing)
    {
        ArgumentNullException.ThrowIfNull(value); ArgumentNullException.ThrowIfNull(routing);
        if (value.CertificateId == Guid.Empty || value.CertificateVersion < 1 || value.Listeners is null ||
            value.Listeners.Count is < 1 or > 16 || routing.Hostnames.Count == 0) throw Invalid();
        var listeners = value.Listeners.Select(StaticSiteConfiguration.NormalizeListener)
            .OrderBy(listener => listener.Address, StringComparer.Ordinal).ThenBy(listener => listener.Port).ToArray();
        if (listeners.Distinct().Count() != listeners.Length || listeners.Any(listener => !routing.Listeners.Contains(listener)))
            throw Invalid();
        return value with { Listeners = Array.AsReadOnly(listeners) };
    }

    public static WebsiteDraftTlsSnapshot Normalize(WebsiteDraftTlsSnapshot value, StaticSiteDefinition routing)
    {
        ArgumentNullException.ThrowIfNull(value); ArgumentNullException.ThrowIfNull(routing);
        if (value.PublicSha256 is null || value.PublicSha256.Length != 64 || value.PublicSha256.Any(c => !char.IsAsciiHexDigitLower(c)))
            throw Invalid();
        var normalized = Normalize(new WebsiteDraftTlsChange(value.CertificateId, value.CertificateVersion, value.Listeners), routing);
        return value with { Listeners = normalized.Listeners };
    }

    public static WebsiteDraftTlsChange? Change(WebsiteDraftTlsSnapshot? value) => value is null ? null :
        new(value.CertificateId, value.CertificateVersion, value.Listeners);

    public static string RevisionDirectory(Guid id, long version, string publicSha256)
    {
        if (id == Guid.Empty || version < 1 || publicSha256 is null || publicSha256.Length != 64 ||
            publicSha256.Any(c => !char.IsAsciiHexDigitLower(c))) throw Invalid();
        return "/runtime/tls/" + id.ToString("N") + "/" + version.ToString(CultureInfo.InvariantCulture) + "-" + publicSha256;
    }

    private static ArgumentException Invalid() => new("WEBSITE_DRAFT_TLS_INVALID");
}
