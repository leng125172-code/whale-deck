using WhaleDeck.Contracts.Agent.V1;

namespace WhaleDeck.Contracts;

public static class WebsiteTlsPublicationBinding
{
    public const uint ProtocolMinor = 104;
    public const string Capability = "websites.confirmed-tls-publication";
    public static bool IsSupported(CapabilitiesResponse response) => WebsiteCertificateStageBinding.IsSupported(response) &&
        response.ProtocolMinor >= ProtocolMinor && response.Capabilities.Contains(Capability);
}
