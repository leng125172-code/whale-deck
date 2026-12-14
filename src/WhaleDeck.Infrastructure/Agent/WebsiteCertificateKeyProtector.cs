using System.Globalization;
using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using WhaleDeck.Application.Sites;

namespace WhaleDeck.Infrastructure.Agent;

public sealed class WebsiteCertificateKeyProtector(IDataProtectionProvider provider) : IWebsiteCertificateKeyProtector
{
    public byte[] Protect(WebsiteCertificateKeyBinding binding, byte[] pkcs8)
    {
        if (pkcs8.Length is < 1 or > 16384) throw new ArgumentException("WEBSITE_CERTIFICATE_INPUT_INVALID");
        try { return Scoped(binding).Protect(pkcs8); }
        catch (Exception error) when (error is CryptographicException or IOException or UnauthorizedAccessException or InvalidOperationException)
        { throw new InvalidOperationException("WEBSITE_CERTIFICATE_KEY_UNAVAILABLE"); }
    }

    public string State(WebsiteCertificateKeyBinding binding, byte[] protectedKey)
    {
        byte[]? plaintext = null;
        try
        {
            if (protectedKey.Length is < 1 or > 32768) return "unavailable";
            plaintext = Scoped(binding).Unprotect(protectedKey);
            return plaintext.Length is > 0 and <= 16384 ? "stored" : "unavailable";
        }
        catch (Exception error) when (error is CryptographicException or IOException or UnauthorizedAccessException or InvalidOperationException)
        { return "unavailable"; }
        finally { if (plaintext is not null) CryptographicOperations.ZeroMemory(plaintext); }
    }

    /// <summary>Private server operation. Never returns decrypted key bytes or shares the Data Protection key ring.</summary>
    public WebsiteCertificateDeliveryEnvelope SealForRuntime(WebsiteCertificateDeliveryBinding binding, string certificateChainPem,
        byte[] protectedKey, WebsiteCertificateDeliveryCipher transport, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(binding); ArgumentNullException.ThrowIfNull(transport);
        binding.RequireCurrent(clock);
        byte[]? plaintext = null;
        try
        {
            if (protectedKey is null || protectedKey.Length is < 1 or > 32768)
                throw new InvalidOperationException("WEBSITE_CERTIFICATE_KEY_UNAVAILABLE");
            plaintext = Scoped(new(binding.Owner, binding.CertificateId, binding.CertificateVersion, binding.PublicSha256)).Unprotect(protectedKey);
            using var material = WebsiteCertificateMaterial.ImportPkcs8(certificateChainPem, plaintext);
            return transport.Seal(binding, material, clock);
        }
        catch (Exception error) when (error is CryptographicException or IOException or UnauthorizedAccessException or WebsiteCertificateException)
        { throw new InvalidOperationException("WEBSITE_CERTIFICATE_KEY_UNAVAILABLE"); }
        finally { if (plaintext is not null) CryptographicOperations.ZeroMemory(plaintext); }
    }

    private IDataProtector Scoped(WebsiteCertificateKeyBinding binding)
    {
        if (string.IsNullOrWhiteSpace(binding.Owner) || binding.Owner.Length > 256 || binding.Id == Guid.Empty || binding.Version < 1 ||
            binding.PublicSha256.Length != 64 || binding.PublicSha256.Any(c => !char.IsAsciiHexDigitLower(c)))
            throw new ArgumentException("WEBSITE_CERTIFICATE_INPUT_INVALID");
        return provider.CreateProtector("WhaleDeck.WebsiteCertificate.PrivateKey.v1", binding.Owner,
            binding.Id.ToString("D"), binding.Version.ToString(CultureInfo.InvariantCulture), binding.PublicSha256);
    }
}
