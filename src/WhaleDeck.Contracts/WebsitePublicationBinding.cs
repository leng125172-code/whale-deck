using System.Security.Cryptography;
using System.Text;
using Google.Protobuf;
using WhaleDeck.Contracts.Agent.V1;

namespace WhaleDeck.Contracts;

public static class WebsitePublicationBinding
{
    public const uint ProtocolMinor = 102;
    public const string Capability = "websites.confirmed-publication";
    public const uint HttpsRedirectProtocolMinor = 109;
    public const string HttpsRedirectCapability = "websites.https-redirect";
    public static bool SupportsHttpsRedirect(CapabilitiesResponse caps) =>
        WebsiteTlsPublicationBinding.IsSupported(caps) && caps.ProtocolMinor >= HttpsRedirectProtocolMinor &&
        caps.Capabilities.Contains(HttpsRedirectCapability);
    public const uint TransferLimitsProtocolMinor = 108;
    public const string TransferLimitsCapability = "websites.transfer-limits";
    public static bool SupportsTransferLimits(CapabilitiesResponse caps) =>
        IsSupported(caps) && caps.ProtocolMinor >= TransferLimitsProtocolMinor && caps.Capabilities.Contains(TransferLimitsCapability);
    public const string Service = "/whaledeck.agent.v1.WebsitePublicationService/";
    public const string Apply = Service + "Apply";
    public const string Inspect = Service + "Inspect";
    public const string GetBinding = Service + "GetBinding";
    public const int MaximumManifestBytes = 4 * 1024 * 1024;
    public const int MaximumRequestBytes = 2 * MaximumManifestBytes + 32768;
    public const int MaximumReplyBytes = 32768;

    public static bool IsMethod(string method) => method is Apply or Inspect or GetBinding;
    public static bool IsSupported(CapabilitiesResponse caps) => caps.ProtocolMajor == 1 && caps.ProtocolMinor >= ProtocolMinor && caps.Capabilities.Contains(Capability);
    public static string Hash(IMessage request) => Convert.ToHexString(SHA256.HashData(request.ToByteArray()));
    public static bool IsValid(WebsitePublicationBindingQuery query) => query.SchemaVersion == 1 && query.CalculateSize() == 2;
    public static string Payload(string expires, string nonce, string method, string hash) => $"whaledeck-website-publication-v1\n{expires}.{nonce}.{method}.{hash}";

    public static bool IsValid(WebsitePublicationRequest request) => request.SchemaVersion == 1 &&
        request.CalculateSize() <= MaximumRequestBytes && Id(request.OperationId) && Id(request.IdempotencyKey) &&
        Id(request.SiteId) && Id(request.DraftRevisionId) && Id(request.LeaseToken) && Text(request.ActorSubject, 256) &&
        request.LoginBinding.Length == 64 && request.LoginBinding.All(c => char.IsAsciiDigit(c) || c is >= 'A' and <= 'F') &&
        request.Action is "Publish" or "Unpublish" && request.DraftVersion is > 0 and < long.MaxValue &&
        request.ExpectedPublishedVersion is >= 0 and < long.MaxValue && request.ExpectedHostVersion is >= 0 and < long.MaxValue &&
        Resource(request.HostResourceId) && Resource(request.ContentRootId) && Hex(request.RuntimeInstanceId) && Hex(request.TopologySha256) &&
        Hex(request.PreviousGeneration) && Hex(request.TargetGeneration) && Hex(request.RequestSha256) && Hex(request.BeforeSha256) && Hex(request.TargetSha256) &&
        Manifest(request.BeforeJson) && Manifest(request.TargetJson);

    public static bool Matches(WebsitePublicationRequest request, WebsitePublicationRpcReceipt receipt) =>
        request.OperationId == receipt.OperationId && request.RuntimeInstanceId == receipt.RuntimeInstanceId &&
        request.PreviousGeneration == receipt.PreviousGeneration && request.TargetGeneration == receipt.TargetGeneration &&
        request.TopologySha256 == receipt.TopologySha256 && receipt.Outcome is "Applied" or "Restored" or "Unknown";

    private static bool Manifest(string text) => text.Length is > 0 and <= MaximumManifestBytes && Encoding.UTF8.GetByteCount(text) <= MaximumManifestBytes;
    private static bool Text(string value, int maximum) => !string.IsNullOrWhiteSpace(value) && value.Length <= maximum && !value.Any(char.IsControl);
    private static bool Id(string value) => Guid.TryParseExact(value, "N", out var id) && id != Guid.Empty && value == id.ToString("N");
    private static bool Resource(string value) => value.Length is > 0 and <= 96 && char.IsAsciiLetterOrDigit(value[0]) &&
        value.All(c => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '.' or '_' or '-');
    private static bool Hex(string value) => value.Length == 64 && value.All(char.IsAsciiHexDigitLower);
}
