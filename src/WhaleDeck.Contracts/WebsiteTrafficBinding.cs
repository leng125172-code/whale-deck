using WhaleDeck.Contracts.Agent.V1;

namespace WhaleDeck.Contracts;

public static class WebsiteTrafficBinding
{
    public const uint ProtocolMinor = 106;
    public const string Capability = "websites.traffic";
    public const string Method = WebsitePublicationBinding.Service + "ReadTraffic";

    public static bool IsSupported(CapabilitiesResponse caps) => WebsitePublicationBinding.IsSupported(caps) &&
        caps.ProtocolMinor >= ProtocolMinor && caps.Capabilities.Contains(Capability);

    public static bool IsValid(WebsiteTrafficQuery query) =>
        query.SchemaVersion == 1 && Guid.TryParseExact(query.SiteId, "N", out var id) &&
        id != Guid.Empty && id.ToString("N") == query.SiteId &&
        query.ActorSubject.Length is > 0 and <= 256 && !string.IsNullOrWhiteSpace(query.ActorSubject) &&
        !query.ActorSubject.Any(char.IsControl) &&
        query.LoginBinding.Length == 64 && query.LoginBinding.All(char.IsAsciiHexDigitUpper) &&
        query.RuntimeInstanceId.Length == 64 && query.RuntimeInstanceId.All(char.IsAsciiHexDigitLower) &&
        query.TopologySha256.Length == 64 && query.TopologySha256.All(char.IsAsciiHexDigitLower) &&
        query.CalculateSize() == new WebsiteTrafficQuery
        {
            SchemaVersion = 1, SiteId = query.SiteId, ActorSubject = query.ActorSubject,
            LoginBinding = query.LoginBinding, RuntimeInstanceId = query.RuntimeInstanceId, TopologySha256 = query.TopologySha256
        }.CalculateSize();
}
