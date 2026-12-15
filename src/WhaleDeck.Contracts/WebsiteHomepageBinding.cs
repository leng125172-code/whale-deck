using System.Text;
using WhaleDeck.Contracts.Agent.V1;

namespace WhaleDeck.Contracts;

public static class WebsiteHomepageBinding
{
    public const uint ProtocolMinor = 107;
    public const string Capability = "websites.homepage";
    public const string Method = WebsitePublicationBinding.Service + "CheckHomepage";

    public static bool IsSupported(CapabilitiesResponse caps) => WebsitePublicationBinding.IsSupported(caps) &&
        caps.ProtocolMinor >= ProtocolMinor && caps.Capabilities.Contains(Capability);

    public static bool IsValid(WebsiteHomepageQuery query) =>
        query.Scope is not null && WebsiteTrafficBinding.IsValid(query.Scope) &&
        query.PublishedVersion is > 0 and < long.MaxValue && query.ListenerIndex is >= 0 and < 16 &&
        query.HostnameIndex is >= 0 and < 32 && query.Generation.Length == 64 && query.Generation.All(char.IsAsciiHexDigitLower) &&
        query.SitesSha256.Length == 64 && query.SitesSha256.All(char.IsAsciiHexDigitLower) &&
        query.SitesJson.Length > 2 && Encoding.UTF8.GetByteCount(query.SitesJson) <= WebsitePublicationBinding.MaximumManifestBytes &&
        query.CalculateSize() == new WebsiteHomepageQuery
        {
            Scope = query.Scope, PublishedVersion = query.PublishedVersion, ListenerIndex = query.ListenerIndex,
            HostnameIndex = query.HostnameIndex, Generation = query.Generation, SitesSha256 = query.SitesSha256, SitesJson = query.SitesJson
        }.CalculateSize();
}
