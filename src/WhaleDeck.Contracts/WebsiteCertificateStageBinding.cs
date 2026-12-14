using System.Text;
using WhaleDeck.Contracts.Agent.V1;

namespace WhaleDeck.Contracts;

public static class WebsiteCertificateStageBinding
{
    public const uint ProtocolMinor = 103;
    public const string Capability = "websites.certificate-stage";
    public const string Method = WebsitePublicationBinding.Service + "StageCertificate";
    public const int MaximumDeliveryBytes = 2 * 1024 * 1024;
    public const int MaximumRequestBytes = WebsitePublicationBinding.MaximumRequestBytes + MaximumDeliveryBytes + 65536;

    public static bool IsSupported(CapabilitiesResponse capabilities) => WebsitePublicationBinding.IsSupported(capabilities) &&
        capabilities.ProtocolMinor >= ProtocolMinor && capabilities.Capabilities.Contains(Capability);

    public static bool IsValid(WebsiteCertificateStageRequest request) => request.SchemaVersion == 1 &&
        request.CalculateSize() <= MaximumRequestBytes && request.Publication is { Action: "Publish" } publication &&
        WebsitePublicationBinding.IsValid(publication) && Bytes(request.PlanJson, 32768) && Hex(request.PlanSha256) &&
        Bytes(request.DeliveryJson, MaximumDeliveryBytes) && Hex(request.DeliverySha256) &&
        Ticks(request.CreatedAtUtcTicks) && Ticks(request.ExpiresAtUtcTicks) && Ticks(request.ConfirmedAtUtcTicks) &&
        Ticks(request.StartedAtUtcTicks) && Ticks(request.LeaseExpiresAtUtcTicks) &&
        request.ExpiresAtUtcTicks - request.CreatedAtUtcTicks == TimeSpan.TicksPerMinute * 5 &&
        request.ConfirmedAtUtcTicks >= request.CreatedAtUtcTicks && request.ConfirmedAtUtcTicks < request.ExpiresAtUtcTicks &&
        request.StartedAtUtcTicks >= request.ConfirmedAtUtcTicks && request.LeaseExpiresAtUtcTicks > request.StartedAtUtcTicks;

    private static bool Ticks(long ticks) => ticks >= DateTimeOffset.UnixEpoch.UtcTicks && ticks <= DateTimeOffset.MaxValue.UtcTicks;
    private static bool Hex(string text) => text.Length == 64 && text.All(char.IsAsciiHexDigitLower);
    private static bool Bytes(string text, int maximum) => text.Length is > 1 && text.Length <= maximum && Encoding.UTF8.GetByteCount(text) <= maximum;
}
