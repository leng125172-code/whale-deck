using System.Security.Cryptography;
using Microsoft.Extensions.Configuration;
using WhaleDeck.Application.Sites;

namespace WhaleDeck.Infrastructure.Agent;

/// <summary>API-only key conversion. Worker never receives the API Data Protection provider.</summary>
public sealed class WebsiteCertificateRuntimeSealer(WebsiteCertificateKeyProtector protector, IConfiguration configuration)
    : IWebsiteCertificateRuntimeSealer
{
    public WebsiteCertificateDeliveryEnvelope Seal(WebsiteCertificateDeliveryBinding binding, string chainPem, byte[] protectedKey, TimeProvider clock)
    {
        byte[]? secret = null;
        try
        {
            var path = configuration["Agent:CapabilityKeyFile"] ?? "/run/secrets/agent-capability.key";
            using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                if (file.Length is < 32 or > 4096) throw new InvalidOperationException("WEBSITE_CERTIFICATE_DELIVERY_UNAVAILABLE");
                secret = new byte[checked((int)file.Length)]; file.ReadExactly(secret);
                if (file.ReadByte() != -1) throw new InvalidOperationException("WEBSITE_CERTIFICATE_DELIVERY_UNAVAILABLE");
            }
            using var cipher = new WebsiteCertificateDeliveryCipher(secret);
            return protector.SealForRuntime(binding, chainPem, protectedKey, cipher, clock);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or CryptographicException)
        { throw new InvalidOperationException("WEBSITE_CERTIFICATE_DELIVERY_UNAVAILABLE"); }
        finally { if (secret is not null) CryptographicOperations.ZeroMemory(secret); }
    }
}
