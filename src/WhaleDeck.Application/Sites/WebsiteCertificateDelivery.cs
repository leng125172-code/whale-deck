using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace WhaleDeck.Application.Sites;

/// <summary>Expected values come from committed publication metadata and installed host policy, never the envelope itself.</summary>
public sealed record WebsiteCertificateDeliveryBinding(string Owner, string LoginBinding, Guid OperationId,
    string RequestSha256, string PlanSha256, string HostResourceId, string ContentRootId, string InstanceId,
    string TopologySha256, string TargetGeneration, Guid CertificateId, long CertificateVersion, string PublicSha256,
    DateTimeOffset IssuedAtUtc, DateTimeOffset ExpiresAtUtc)
{
    public override string ToString() => "Website certificate delivery binding [private context redacted]";

    public void RequireCurrent(TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(clock);
        if (string.IsNullOrWhiteSpace(Owner) || Owner.Length > 256 || Owner.Any(char.IsControl) ||
            LoginBinding is not { Length: 64 } || LoginBinding.Any(c => !char.IsAsciiDigit(c) && c is not (>= 'A' and <= 'F')) ||
            OperationId == Guid.Empty || !Hex(RequestSha256) || !Hex(PlanSha256) || !Resource(HostResourceId) ||
            !Resource(ContentRootId) || !Hex(InstanceId) || !Hex(TopologySha256) || !Hex(TargetGeneration) ||
            CertificateId == Guid.Empty || CertificateVersion < 1 || !Hex(PublicSha256) ||
            IssuedAtUtc.Offset != TimeSpan.Zero || ExpiresAtUtc.Offset != TimeSpan.Zero ||
            ExpiresAtUtc <= IssuedAtUtc || ExpiresAtUtc - IssuedAtUtc > TimeSpan.FromMinutes(5)) throw Invalid();
        var now = clock.GetUtcNow();
        if (now < IssuedAtUtc || now >= ExpiresAtUtc) throw Invalid();
    }

    private static bool Hex(string? value) => value is { Length: 64 } && value.All(char.IsAsciiHexDigitLower);
    private static bool Resource(string? value) => value is { Length: > 0 and <= 96 } && char.IsAsciiLetterOrDigit(value[0]) &&
        value.All(c => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '.' or '_' or '-');
    internal static InvalidOperationException Invalid() => new("WEBSITE_CERTIFICATE_DELIVERY_INVALID");
}

/// <summary>Only encrypted key bytes cross the private transport. This is never a browser response.</summary>
public sealed record WebsiteCertificateDeliveryEnvelope(WebsiteCertificateDeliveryBinding Binding,
    string CertificateChainPem, string Ciphertext)
{
    public override string ToString() => "Website certificate delivery [private material redacted]";
}

/// <summary>Separate-purpose transport encryption; does not authorize a publication or establish certificate trust.</summary>
public sealed class WebsiteCertificateDeliveryCipher : IDisposable
{
    private const int Overhead = 29;
    private readonly object gate = new();
    private byte[]? key;

    public WebsiteCertificateDeliveryCipher(ReadOnlySpan<byte> capabilitySecret)
    {
        if (capabilitySecret.Length is < 32 or > 4096) throw WebsiteCertificateDeliveryBinding.Invalid();
        key = HMACSHA256.HashData(capabilitySecret, "whaledeck-website-certificate-delivery-v1"u8);
    }

    public WebsiteCertificateDeliveryEnvelope Seal(WebsiteCertificateDeliveryBinding binding,
        WebsiteCertificateMaterial material, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(binding); ArgumentNullException.ThrowIfNull(material);
        binding.RequireCurrent(clock);
        var revision = new StaticSiteTlsCertificate(binding.CertificateId, binding.CertificateVersion, material);
        if (revision.PublicSha256 != binding.PublicSha256) throw WebsiteCertificateDeliveryBinding.Invalid();
        var plaintext = material.ExportPkcs8PrivateKey();
        try
        {
            var bytes = new byte[plaintext.Length + Overhead]; bytes[0] = 1;
            RandomNumberGenerator.Fill(bytes.AsSpan(1, 12));
            lock (gate)
            {
                using var cipher = new AesGcm(RequireKey(), 16);
                cipher.Encrypt(bytes.AsSpan(1, 12), plaintext, bytes.AsSpan(Overhead), bytes.AsSpan(13, 16), Context(binding, revision.ChainPem));
            }
            return new(binding, revision.ChainPem, Convert.ToBase64String(bytes));
        }
        finally { CryptographicOperations.ZeroMemory(plaintext); }
    }

    public WebsiteCertificateMaterial Open(WebsiteCertificateDeliveryBinding expected,
        WebsiteCertificateDeliveryEnvelope envelope, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(expected); ArgumentNullException.ThrowIfNull(envelope);
        expected.RequireCurrent(clock);
        if (expected != envelope.Binding || envelope.CertificateChainPem is null || envelope.CertificateChainPem.Length is < 1 or > WebsiteCertificateMaterial.MaximumChainPemCharacters ||
            envelope.Ciphertext is null || envelope.Ciphertext.Length is < 40 or > 22000) throw WebsiteCertificateDeliveryBinding.Invalid();
        byte[]? plaintext = null;
        try
        {
            var bytes = Convert.FromBase64String(envelope.Ciphertext);
            if (bytes.Length is <= Overhead or > 16384 + Overhead || bytes[0] != 1) throw WebsiteCertificateDeliveryBinding.Invalid();
            plaintext = new byte[bytes.Length - Overhead];
            lock (gate)
            {
                using var cipher = new AesGcm(RequireKey(), 16);
                cipher.Decrypt(bytes.AsSpan(1, 12), bytes.AsSpan(Overhead), bytes.AsSpan(13, 16), plaintext, Context(expected, envelope.CertificateChainPem));
            }
            var material = WebsiteCertificateMaterial.ImportPkcs8(envelope.CertificateChainPem, plaintext);
            try
            {
                var revision = new StaticSiteTlsCertificate(expected.CertificateId, expected.CertificateVersion, material);
                if (revision.PublicSha256 != expected.PublicSha256 || revision.ChainPem != envelope.CertificateChainPem)
                    throw WebsiteCertificateDeliveryBinding.Invalid();
                return material;
            }
            catch { material.Dispose(); throw; }
        }
        catch (Exception error) when (error is CryptographicException or FormatException or WebsiteCertificateException or ArgumentException)
        { throw WebsiteCertificateDeliveryBinding.Invalid(); }
        finally { if (plaintext is not null) CryptographicOperations.ZeroMemory(plaintext); }
    }

    private static byte[] Context(WebsiteCertificateDeliveryBinding binding, string chain) => JsonSerializer.SerializeToUtf8Bytes(new
    { purpose = "WhaleDeck.WebsiteCertificate.Delivery.v1", binding, chainSha256 = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(chain))) });

    private byte[] RequireKey() => key ?? throw new ObjectDisposedException(nameof(WebsiteCertificateDeliveryCipher));
    public void Dispose()
    {
        lock (gate) { if (key is not null) CryptographicOperations.ZeroMemory(key); key = null; }
    }
}
