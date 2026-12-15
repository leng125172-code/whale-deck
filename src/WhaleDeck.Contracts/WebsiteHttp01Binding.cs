using System.Text;
using WhaleDeck.Contracts.Agent.V1;

namespace WhaleDeck.Contracts;

public static class WebsiteHttp01Binding
{
    public const uint ProtocolMinor = 105;
    public const string Capability = "websites.acme-http01";
    public const string Method = WebsitePublicationBinding.Service + "Http01";

    public static bool IsSupported(CapabilitiesResponse caps) => WebsiteTlsPublicationBinding.IsSupported(caps) &&
        caps.ProtocolMinor >= ProtocolMinor && caps.Capabilities.Contains(Capability);

    public static bool IsValid(WebsiteHttp01Request request)
    {
        if (request.SchemaVersion != 1 || !Id(request.LeaseId)) return false;
        if (request.Action is "Refresh" or "Close")
            return request.Start is null && UpperHash(request.OpenSha256) && request.CalculateSize() <= 160;
        if (request.Action != "Open" || request.Start is not { } start || request.OpenSha256.Length != 0 ||
            request.CalculateSize() > WebsitePublicationBinding.MaximumManifestBytes + 8192) return false;
        return Id(start.OrderId) && Id(start.SiteId) && start.PublishedVersion is > 0 and < long.MaxValue &&
            start.ActorSubject.Length is > 0 and <= 256 && !string.IsNullOrWhiteSpace(start.ActorSubject) &&
            !start.ActorSubject.Any(char.IsControl) && UpperHash(start.LoginBinding) &&
            LowerHash(start.RuntimeInstanceId) && LowerHash(start.Generation) && LowerHash(start.SitesSha256) &&
            start.SitesJson.Length > 2 && Encoding.UTF8.GetByteCount(start.SitesJson) <= WebsitePublicationBinding.MaximumManifestBytes &&
            start.Hostname.Length is > 0 and <= 253 && start.Hostname.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '.') &&
            start.Token.Length is >= 22 and <= 512 && Base64Url(start.Token) &&
            start.KeyAuthorization.Length == start.Token.Length + 44 &&
            start.KeyAuthorization.StartsWith(start.Token + ".", StringComparison.Ordinal) &&
            Base64Url(start.KeyAuthorization[(start.Token.Length + 1)..]);
    }

    private static bool Id(string value) => Guid.TryParseExact(value, "N", out var id) && id != Guid.Empty && id.ToString("N") == value;
    private static bool UpperHash(string value) => value.Length == 64 && value.All(char.IsAsciiHexDigitUpper);
    private static bool LowerHash(string value) => value.Length == 64 && value.All(char.IsAsciiHexDigitLower);
    private static bool Base64Url(string value) => value.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-');
}
