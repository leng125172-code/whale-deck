using System.Globalization;
using System.Formats.Asn1;
using System.Net;
using System.Numerics;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace WhaleDeck.Application.Sites;

public enum WebsiteCertificateKeyAlgorithm { EcdsaP256, EcdsaP384, Rsa2048, Rsa3072 }

public sealed record WebsiteCertificateInformation(string Sha256, string Subject, string Issuer,
    DateTimeOffset NotBeforeUtc, DateTimeOffset NotAfterUtc, string KeyAlgorithm, int KeyBits,
    IReadOnlyList<string> DnsNames, IReadOnlyList<string> IpAddresses, IReadOnlyList<string> ChainSha256)
{
    // Parsing and a matching private key do not establish issuer trust.
    public bool TrustValidated { get; }
}

public sealed class WebsiteCertificateException : Exception
{
    public string Code { get; }
    internal WebsiteCertificateException(string code) : base(code) => Code = code;
}

/// <summary>
/// Owned in-memory key material. Only public metadata is serializable. No persistence,
/// network access, trust-store changes, user permission or deployment is performed here.
/// </summary>
public sealed class WebsiteCertificateMaterial : IDisposable
{
    public const int MaximumChainPemCharacters = 1024 * 1024;
    public const int MaximumKeyPemCharacters = 16384;
    public const int MaximumCertificates = 16;
    public const int MaximumNames = 100;
    private readonly object gate = new();
    private X509Certificate2? leaf;
    private readonly X509Certificate2[] issuers;
    public WebsiteCertificateInformation Information { get; }

    private WebsiteCertificateMaterial(X509Certificate2 certificate, X509Certificate2[] chain)
    {
        leaf = certificate; issuers = chain;
        Information = Inspect(certificate, chain);
    }

    public static WebsiteCertificateMaterial ImportPem(string certificateChainPem, string privateKeyPem)
    {
        X509Certificate2? certificate = null;
        var chain = new List<X509Certificate2>();
        try
        {
            var certificates = PemBlocks(certificateChainPem, MaximumChainPemCharacters, MaximumCertificates, ["CERTIFICATE"]);
            var keys = PemBlocks(privateKeyPem, MaximumKeyPemCharacters, 1,
                ["PRIVATE KEY", "RSA PRIVATE KEY", "EC PRIVATE KEY"]);
            using (var publicCertificate = X509Certificate2.CreateFromPem(certificates[0]))
                _ = InspectPublicKey(publicCertificate);
            CheckPrivateKeyEnvelope(keys[0]);
            certificate = X509Certificate2.CreateFromPem(certificates[0], keys[0]);
            foreach (var text in certificates.Skip(1)) chain.Add(X509Certificate2.CreateFromPem(text));
            var result = new WebsiteCertificateMaterial(certificate, chain.ToArray());
            certificate = null; chain.Clear();
            return result;
        }
        catch (WebsiteCertificateException) { throw; }
        catch (Exception error) when (error is CryptographicException or ArgumentException or InvalidOperationException or AsnContentException)
        {
            // Provider errors are intentionally not attached: input and key details stay private.
            throw Reject("WEBSITE_CERTIFICATE_MATERIAL_INVALID");
        }
        finally
        {
            certificate?.Dispose();
            foreach (var issuer in chain) issuer.Dispose();
        }
    }

    /// <summary>Imports owned key bytes without creating an immutable PEM string containing a private key.</summary>
    public static WebsiteCertificateMaterial ImportPkcs8(string certificateChainPem, ReadOnlySpan<byte> pkcs8)
    {
        X509Certificate2? certificate = null;
        var chain = new List<X509Certificate2>();
        try
        {
            if (pkcs8.Length is < 1 or > 16384) throw Reject("WEBSITE_CERTIFICATE_MATERIAL_INVALID");
            var inspected = pkcs8.ToArray();
            try { CheckPrivateKeyDer("PRIVATE KEY", inspected); }
            finally { CryptographicOperations.ZeroMemory(inspected); }
            var certificates = PemBlocks(certificateChainPem, MaximumChainPemCharacters, MaximumCertificates, ["CERTIFICATE"]);
            using var publicCertificate = X509Certificate2.CreateFromPem(certificates[0]);
            _ = InspectPublicKey(publicCertificate);
            using var publicRsa = publicCertificate.GetRSAPublicKey();
            if (publicRsa is not null)
            {
                using var rsa = RSA.Create(); rsa.ImportPkcs8PrivateKey(pkcs8, out var read);
                if (read != pkcs8.Length) throw Reject("WEBSITE_CERTIFICATE_MATERIAL_INVALID");
                certificate = publicCertificate.CopyWithPrivateKey(rsa);
            }
            else
            {
                using var ec = ECDsa.Create(); ec.ImportPkcs8PrivateKey(pkcs8, out var read);
                if (read != pkcs8.Length) throw Reject("WEBSITE_CERTIFICATE_MATERIAL_INVALID");
                certificate = publicCertificate.CopyWithPrivateKey(ec);
            }
            foreach (var text in certificates.Skip(1)) chain.Add(X509Certificate2.CreateFromPem(text));
            var result = new WebsiteCertificateMaterial(certificate, chain.ToArray());
            certificate = null; chain.Clear(); return result;
        }
        catch (WebsiteCertificateException) { throw; }
        catch (Exception error) when (error is CryptographicException or ArgumentException or InvalidOperationException or AsnContentException)
        { throw Reject("WEBSITE_CERTIFICATE_MATERIAL_INVALID"); }
        finally { certificate?.Dispose(); foreach (var issuer in chain) issuer.Dispose(); }
    }

    public static WebsiteCertificateMaterial CreateSelfSigned(IReadOnlyList<string> names,
        WebsiteCertificateKeyAlgorithm algorithm, int days, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(time);
        if (names is null || names.Count is < 1 or > MaximumNames || days is < 1 or > 825 ||
            !Enum.IsDefined(algorithm)) throw Reject("WEBSITE_CERTIFICATE_INPUT_INVALID");
        var normalized = names.Select(name => NormalizeName(name, allowWildcard: true)).ToArray();
        if (normalized.Distinct(StringComparer.Ordinal).Count() != normalized.Length)
            throw Reject("WEBSITE_CERTIFICATE_INPUT_INVALID");
        var subject = new X500DistinguishedNameBuilder();
        subject.AddCommonName(normalized[0].Length <= 64 ? normalized[0] : "WhaleDeck website");
        using AsymmetricAlgorithm key = algorithm switch
        {
            WebsiteCertificateKeyAlgorithm.EcdsaP256 => ECDsa.Create(ECCurve.NamedCurves.nistP256),
            WebsiteCertificateKeyAlgorithm.EcdsaP384 => ECDsa.Create(ECCurve.NamedCurves.nistP384),
            WebsiteCertificateKeyAlgorithm.Rsa2048 => RSA.Create(2048),
            _ => RSA.Create(3072)
        };
        var request = key is RSA rsa
            ? new CertificateRequest(subject.Build(), rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)
            : new CertificateRequest(subject.Build(), (ECDsa)key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature |
            (key is RSA ? X509KeyUsageFlags.KeyEncipherment : 0), true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
            new OidCollection { new("1.3.6.1.5.5.7.3.1") }, false));
        request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, false));
        var san = new SubjectAlternativeNameBuilder();
        foreach (var name in normalized)
        {
            if (IPAddress.TryParse(name, out var address)) san.AddIpAddress(address);
            else san.AddDnsName(name);
        }
        request.CertificateExtensions.Add(san.Build());
        var now = time.GetUtcNow();
        var certificate = request.CreateSelfSigned(now.AddMinutes(-5), now.AddDays(days));
        try { return new(certificate, []); }
        catch { certificate.Dispose(); throw; }
    }

    /// <summary>Checks SAN and time only. This is neither an authorization nor an issuer-trust decision.</summary>
    public void CheckHostnameAndTime(string hostname, DateTimeOffset now)
    {
        var name = NormalizeName(hostname, allowWildcard: false);
        lock (gate)
        {
            var certificate = RequireLeaf();
            if (now < Information.NotBeforeUtc) throw Reject("WEBSITE_CERTIFICATE_NOT_YET_VALID");
            if (now >= Information.NotAfterUtc) throw Reject("WEBSITE_CERTIFICATE_EXPIRED");
            if (!certificate.MatchesHostname(name, allowWildcards: true, allowCommonName: false))
                throw Reject("WEBSITE_CERTIFICATE_HOST_MISMATCH");
        }
    }

    public string ExportCertificateChainPem()
    {
        lock (gate) return string.Join('\n', new[] { RequireLeaf() }.Concat(issuers).Select(c => c.ExportCertificatePem())) + "\n";
    }

    /// <summary>For server-side secret storage only. The owner must zero the returned bytes after sealing.</summary>
    public byte[] ExportPkcs8PrivateKey()
    {
        lock (gate)
        {
            var certificate = RequireLeaf();
            using var rsa = certificate.GetRSAPrivateKey();
            if (rsa is not null) return rsa.ExportPkcs8PrivateKey();
            using var ec = certificate.GetECDsaPrivateKey();
            return ec?.ExportPkcs8PrivateKey() ?? throw Reject("WEBSITE_CERTIFICATE_KEY_UNSUPPORTED");
        }
    }

    /// <summary>Returns an independently owned TLS certificate; the caller must dispose it.</summary>
    public X509Certificate2 CreateTlsCertificate()
    {
        lock (gate)
        {
            var certificate = RequireLeaf();
            using var publicCopy = X509CertificateLoader.LoadCertificate(certificate.RawData);
            using var rsa = certificate.GetRSAPrivateKey();
            if (rsa is not null) return publicCopy.CopyWithPrivateKey(rsa);
            using var ec = certificate.GetECDsaPrivateKey();
            return ec is not null ? publicCopy.CopyWithPrivateKey(ec) : throw Reject("WEBSITE_CERTIFICATE_KEY_UNSUPPORTED");
        }
    }

    public override string ToString() => "Website certificate [private material redacted]";
    public void Dispose()
    {
        lock (gate)
        {
            leaf?.Dispose(); leaf = null;
            foreach (var issuer in issuers) issuer.Dispose();
        }
    }

    private X509Certificate2 RequireLeaf() => leaf ?? throw new ObjectDisposedException(nameof(WebsiteCertificateMaterial));

    private static WebsiteCertificateInformation Inspect(X509Certificate2 certificate, X509Certificate2[] chain)
    {
        if (!certificate.HasPrivateKey) throw Reject("WEBSITE_CERTIFICATE_MATERIAL_INVALID");
        return InspectPublic(certificate, chain);
    }

    internal static WebsiteCertificateInformation InspectPublic(X509Certificate2 certificate, X509Certificate2[] chain)
    {
        if (certificate.Extensions.Cast<X509Extension>()
            .GroupBy(e => e.Oid?.Value, StringComparer.Ordinal).Any(group => group.Count() > 1))
            throw Reject("WEBSITE_CERTIFICATE_MATERIAL_INVALID");
        var fingerprints = new[] { certificate }.Concat(chain).Select(c => c.GetCertHashString(HashAlgorithmName.SHA256).ToLowerInvariant()).ToArray();
        if (fingerprints.Distinct(StringComparer.Ordinal).Count() != fingerprints.Length)
            throw Reject("WEBSITE_CERTIFICATE_CHAIN_INVALID");
        var previous = certificate;
        foreach (var issuer in chain)
        {
            if (!previous.IssuerName.RawData.AsSpan().SequenceEqual(issuer.SubjectName.RawData))
                throw Reject("WEBSITE_CERTIFICATE_CHAIN_INVALID");
            var constraints = issuer.Extensions.OfType<X509BasicConstraintsExtension>().SingleOrDefault();
            if (constraints?.CertificateAuthority is not true) throw Reject("WEBSITE_CERTIFICATE_CHAIN_INVALID");
            previous = issuer;
        }
        if (certificate.Extensions.OfType<X509BasicConstraintsExtension>().Any(e => e.CertificateAuthority))
            throw Reject("WEBSITE_CERTIFICATE_CA_NOT_SERVER");
        var usage = certificate.Extensions.OfType<X509KeyUsageExtension>().SingleOrDefault();
        if (usage is not null && !usage.KeyUsages.HasFlag(X509KeyUsageFlags.DigitalSignature))
            throw Reject("WEBSITE_CERTIFICATE_SERVER_USAGE_REQUIRED");
        var eku = certificate.Extensions.OfType<X509EnhancedKeyUsageExtension>().SingleOrDefault();
        if (eku is not null && !eku.EnhancedKeyUsages.Cast<Oid>().Any(oid => oid.Value is "1.3.6.1.5.5.7.3.1" or "2.5.29.37.0"))
            throw Reject("WEBSITE_CERTIFICATE_SERVER_USAGE_REQUIRED");
        var (algorithm, bits) = InspectPublicKey(certificate);
        var extension = certificate.Extensions.SingleOrDefault(e => e.Oid?.Value == "2.5.29.17")
            ?? throw Reject("WEBSITE_CERTIFICATE_SAN_REQUIRED");
        var san = new X509SubjectAlternativeNameExtension(extension.RawData, extension.Critical);
        var dns = san.EnumerateDnsNames().Select(name => NormalizeName(name, allowWildcard: true)).Order(StringComparer.Ordinal).ToArray();
        var ips = san.EnumerateIPAddresses().Select(ip => NormalizeName(ip.ToString(), allowWildcard: false)).Order(StringComparer.Ordinal).ToArray();
        if (dns.Length + ips.Length is < 1 or > MaximumNames || dns.Distinct(StringComparer.Ordinal).Count() != dns.Length ||
            ips.Distinct(StringComparer.Ordinal).Count() != ips.Length)
            throw Reject("WEBSITE_CERTIFICATE_SAN_REQUIRED");
        return new(fingerprints[0], certificate.Subject, certificate.Issuer,
            new(certificate.NotBefore.ToUniversalTime()), new(certificate.NotAfter.ToUniversalTime()), algorithm, bits,
            Array.AsReadOnly(dns), Array.AsReadOnly(ips), Array.AsReadOnly(fingerprints));
    }

    private static (string Algorithm, int Bits) InspectPublicKey(X509Certificate2 certificate)
    {
        using var rsa = certificate.GetRSAPublicKey();
        if (rsa is not null)
        {
            if (rsa.KeySize is < 2048 or > 8192) throw Reject("WEBSITE_CERTIFICATE_KEY_UNSUPPORTED");
            return ("RSA", rsa.KeySize);
        }
        using var ec = certificate.GetECDsaPublicKey();
        if (ec is null || ec.ExportParameters(false).Curve.Oid.Value is not
            ("1.2.840.10045.3.1.7" or "1.3.132.0.34" or "1.3.132.0.35"))
            throw Reject("WEBSITE_CERTIFICATE_KEY_UNSUPPORTED");
        return ("ECDSA", ec.KeySize);
    }

    private static void CheckPrivateKeyEnvelope(string pem)
    {
        if (!PemEncoding.TryFind(pem, out var fields)) throw Reject("WEBSITE_CERTIFICATE_INPUT_INVALID");
        var bytes = Convert.FromBase64String(pem[fields.Base64Data]);
        try { CheckPrivateKeyDer(pem[fields.Label], bytes); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    private static void CheckPrivateKeyDer(string label, byte[] bytes)
    {
        byte[]? inner = null;
        try
        {
            if (label == "PRIVATE KEY")
            {
                var reader = new AsnReader(bytes, AsnEncodingRules.DER); var outer = reader.ReadSequence();
                reader.ThrowIfNotEmpty();
                if (outer.ReadInteger() != 0) throw Reject("WEBSITE_CERTIFICATE_INPUT_INVALID");
                var algorithm = outer.ReadSequence(); var oid = algorithm.ReadObjectIdentifier();
                inner = outer.ReadOctetString();
                outer.ThrowIfNotEmpty();
                if (oid == "1.2.840.113549.1.1.1") CheckRsa(inner);
                else if (oid == "1.2.840.10045.2.1") CheckEc(inner);
                else throw Reject("WEBSITE_CERTIFICATE_KEY_UNSUPPORTED");
            }
            else if (label == "RSA PRIVATE KEY") CheckRsa(bytes);
            else if (label == "EC PRIVATE KEY") CheckEc(bytes);
        }
        finally
        {
            if (inner is not null) CryptographicOperations.ZeroMemory(inner);
        }

        static void CheckEc(byte[] der)
        {
            var reader = new AsnReader(der, AsnEncodingRules.DER); var sequence = reader.ReadSequence();
            reader.ThrowIfNotEmpty();
            if (sequence.ReadInteger() != 1) throw Reject("WEBSITE_CERTIFICATE_INPUT_INVALID");
            var scalar = sequence.ReadOctetString();
            try
            {
                if (scalar.Length is < 1 or > 66) throw Reject("WEBSITE_CERTIFICATE_KEY_UNSUPPORTED");
            }
            finally { CryptographicOperations.ZeroMemory(scalar); }
        }

        static void CheckRsa(byte[] der)
        {
            var reader = new AsnReader(der, AsnEncodingRules.DER); var sequence = reader.ReadSequence();
            reader.ThrowIfNotEmpty();
            if (sequence.ReadInteger() != 0) throw Reject("WEBSITE_CERTIFICATE_KEY_UNSUPPORTED");
            var modulus = sequence.ReadIntegerBytes().Span;
            if (modulus.IsEmpty || (modulus[0] & 128) != 0) throw Reject("WEBSITE_CERTIFICATE_INPUT_INVALID");
            if (modulus[0] == 0) modulus = modulus[1..];
            var bits = modulus.Length == 0 ? 0 : (modulus.Length - 1) * 8 + 32 - BitOperations.LeadingZeroCount((uint)modulus[0]);
            if (bits is < 2048 or > 8192) throw Reject("WEBSITE_CERTIFICATE_KEY_UNSUPPORTED");
            // Bound every remaining RSA integer before the native key provider sees it.
            for (var i = 0; i < 7; i++)
            {
                var integer = sequence.ReadIntegerBytes().Span;
                if (integer.IsEmpty || (integer[0] & 128) != 0 || integer.Length > modulus.Length + 1)
                    throw Reject("WEBSITE_CERTIFICATE_INPUT_INVALID");
            }
            sequence.ThrowIfNotEmpty();
        }
    }

    private static string[] PemBlocks(string text, int maximum, int count, string[] labels)
    {
        if (text is null || text.Length > maximum) throw Reject("WEBSITE_CERTIFICATE_INPUT_INVALID");
        var remaining = text.AsSpan(); var blocks = new List<string>();
        while (PemEncoding.TryFind(remaining, out var fields))
        {
            var start = fields.Location.Start.GetOffset(remaining.Length);
            if (!remaining[..start].Trim().IsEmpty || !labels.Contains(remaining[fields.Label].ToString(), StringComparer.Ordinal) ||
                blocks.Count == count) throw Reject("WEBSITE_CERTIFICATE_INPUT_INVALID");
            blocks.Add(remaining[fields.Location].ToString());
            remaining = remaining[fields.Location.End.GetOffset(remaining.Length)..];
        }
        if (!remaining.Trim().IsEmpty || blocks.Count == 0) throw Reject("WEBSITE_CERTIFICATE_INPUT_INVALID");
        return blocks.ToArray();
    }

    internal static string[] PublicCertificatePemBlocks(string text) =>
        PemBlocks(text, MaximumChainPemCharacters, MaximumCertificates, ["CERTIFICATE"]);

    internal static string NormalizeName(string value, bool allowWildcard)
    {
        if (string.IsNullOrEmpty(value) || value.Length > 255 || value != value.Trim() || value.Any(char.IsControl) ||
            value.Contains('%') || value.Contains('[') || value.Contains(']')) throw Reject("WEBSITE_CERTIFICATE_INPUT_INVALID");
        if (IPAddress.TryParse(value, out var address))
        {
            if (address.IsIPv4MappedToIPv6 || address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any) ||
                address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork && address.ToString() != value)
                throw Reject("WEBSITE_CERTIFICATE_INPUT_INVALID");
            return address.ToString();
        }
        var wildcard = value.StartsWith("*.", StringComparison.Ordinal);
        if (wildcard && !allowWildcard) throw Reject("WEBSITE_CERTIFICATE_INPUT_INVALID");
        if (wildcard) value = value[2..];
        string ascii;
        try { ascii = new IdnMapping { UseStd3AsciiRules = true }.GetAscii(value).ToLowerInvariant(); }
        catch (ArgumentException) { throw Reject("WEBSITE_CERTIFICATE_INPUT_INVALID"); }
        if (ascii.EndsWith('.')) ascii = ascii[..^1];
        var labels = ascii.Split('.');
        if (ascii.Length is < 1 or > 253 || wildcard && labels.Length < 2 || labels.Any(label =>
            label.Length is < 1 or > 63 || !char.IsAsciiLetterOrDigit(label[0]) || !char.IsAsciiLetterOrDigit(label[^1]) ||
            label.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '-')))
            throw Reject("WEBSITE_CERTIFICATE_INPUT_INVALID");
        return wildcard ? "*." + ascii : ascii;
    }

    private static WebsiteCertificateException Reject(string code) => new(code);
}
