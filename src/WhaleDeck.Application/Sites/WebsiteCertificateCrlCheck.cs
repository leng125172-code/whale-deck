using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace WhaleDeck.Application.Sites;

public sealed record WebsiteCertificateCrlResult(string Status, string? ErrorCode,
    DateTimeOffset? ThisUpdateUtc = null, DateTimeOffset? NextUpdateUtc = null, string? CrlSha256 = null);

/// <summary>Verifies an applicable, all-reasons direct-issuer CRL for one certificate. NotListed is not a chain-trust result.
/// No network, trust-store or private-key access occurs here. Unsupported CRL scopes return Unknown.</summary>
public sealed class WebsiteCertificateCrlCheck(TimeProvider clock)
{
    public const int MaximumBytes = 8 * 1024 * 1024;
    public const int MaximumEntries = 100_000;
    private const string AuthorityKeyIdentifier = "2.5.29.35";
    private const string CrlNumber = "2.5.29.20";

    public WebsiteCertificateCrlResult Check(ReadOnlyMemory<byte> crlDer, X509Certificate2 certificate,
        X509Certificate2 issuer, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (crlDer.Length is 0 or > MaximumBytes || certificate.RawDataMemory.Length > 1024 * 1024 || issuer.RawDataMemory.Length > 1024 * 1024)
            return new("Unknown", "CRL_SIZE_INVALID");
        // Own the bounded response so a caller cannot mutate bytes between parsing and signature verification.
        var frozen = crlDer.ToArray();
        try
        {
            var now = clock.GetUtcNow();
            token.ThrowIfCancellationRequested();
            Require(!certificate.Extensions.Any(value => value.Oid?.Value == "2.5.29.46"), "CRL_SCOPE_UNSUPPORTED");
            Require(now >= issuer.NotBefore.ToUniversalTime() && now <= issuer.NotAfter.ToUniversalTime(), "CRL_ISSUER_TIME_INVALID");
            Require(certificate.IssuerName.RawData.AsSpan().SequenceEqual(issuer.SubjectName.RawData), "CRL_ISSUER_MISMATCH");
            var ca = issuer.Extensions.OfType<X509BasicConstraintsExtension>().SingleOrDefault();
            var usage = issuer.Extensions.OfType<X509KeyUsageExtension>().SingleOrDefault();
            Require(ca?.CertificateAuthority == true && usage is not null &&
                (usage.KeyUsages & (X509KeyUsageFlags.CrlSign | X509KeyUsageFlags.KeyCertSign)) ==
                (X509KeyUsageFlags.CrlSign | X509KeyUsageFlags.KeyCertSign), "CRL_ISSUER_USAGE_INVALID");
            var target = Signed(certificate.RawDataMemory);
            var certBody = new AsnReader(target.Body, AsnEncodingRules.DER).ReadSequence();
            if (certBody.PeekTag().HasSameClassAndValue(new Asn1Tag(TagClass.ContextSpecific, 0))) certBody.ReadEncodedValue();
            var serial = Serial(certBody);
            Require(certBody.ReadEncodedValue().Span.SequenceEqual(target.Algorithm.Span), "CRL_CERTIFICATE_ALGORITHM_MISMATCH");
            Verify(target, issuer);

            var signed = Signed(frozen);
            Verify(signed, issuer);
            token.ThrowIfCancellationRequested();
            var body = new AsnReader(signed.Body, AsnEncodingRules.DER).ReadSequence();
            Require(body.ReadInteger() == 1, "CRL_VERSION_UNSUPPORTED");
            Require(body.ReadEncodedValue().Span.SequenceEqual(signed.Algorithm.Span), "CRL_ALGORITHM_MISMATCH");
            Require(body.ReadEncodedValue().Span.SequenceEqual(issuer.SubjectName.RawData), "CRL_ISSUER_MISMATCH");
            var thisUpdate = Time(body); var nextUpdate = Time(body);
            Require(thisUpdate <= now && now < nextUpdate && thisUpdate < nextUpdate, "CRL_TIME_INVALID");
            var listed = false;
            if (body.HasData && body.PeekTag().HasSameClassAndValue(Asn1Tag.Sequence))
            {
                var entries = body.ReadSequence(); var seen = new HashSet<string>(StringComparer.Ordinal);
                while (entries.HasData)
                {
                    token.ThrowIfCancellationRequested();
                    Require(seen.Count < MaximumEntries, "CRL_ENTRY_LIMIT");
                    var entry = entries.ReadSequence(); var number = Serial(entry);
                    Require(seen.Add(number), "CRL_DUPLICATE_SERIAL");
                    Require(Time(entry) <= thisUpdate, "CRL_ENTRY_TIME_INVALID");
                    if (entry.HasData) EntryExtensions(entry.ReadSequence());
                    entry.ThrowIfNotEmpty();
                    listed |= number == serial;
                }
            }
            var extensions = body.ReadSequence(new Asn1Tag(TagClass.ContextSpecific, 0, true));
            CrlExtensions(extensions.ReadSequence(), issuer, certificate);
            extensions.ThrowIfNotEmpty(); body.ThrowIfNotEmpty();
            token.ThrowIfCancellationRequested();
            return new(listed ? "Revoked" : "NotListed", null, thisUpdate, nextUpdate,
                Convert.ToHexStringLower(SHA256.HashData(frozen)));
        }
        catch (CrlException error) { return new("Unknown", error.Message); }
        catch (Exception error) when (error is AsnContentException or CryptographicException or ArgumentException or InvalidOperationException)
        {
            return new("Unknown", "CRL_INVALID");
        }
    }

    private sealed record SignedData(ReadOnlyMemory<byte> Body, ReadOnlyMemory<byte> Algorithm, byte[] Signature);

    private static SignedData Signed(ReadOnlyMemory<byte> value)
    {
        var reader = new AsnReader(value, AsnEncodingRules.DER); var sequence = reader.ReadSequence();
        var body = sequence.ReadEncodedValue(); var algorithm = sequence.ReadEncodedValue();
        var signature = sequence.ReadBitString(out var unusedBits);
        Require(unusedBits == 0 && signature.Length > 0, "CRL_SIGNATURE_INVALID");
        sequence.ThrowIfNotEmpty(); reader.ThrowIfNotEmpty();
        return new(body, algorithm, signature);
    }

    private static void Verify(SignedData signed, X509Certificate2 issuer)
    {
        var reader = new AsnReader(signed.Algorithm, AsnEncodingRules.DER); var algorithm = reader.ReadSequence();
        var oid = algorithm.ReadObjectIdentifier();
        var rsa = oid is "1.2.840.113549.1.1.11" or "1.2.840.113549.1.1.12" or "1.2.840.113549.1.1.13";
        var hash = oid switch
        {
            "1.2.840.113549.1.1.11" or "1.2.840.10045.4.3.2" => HashAlgorithmName.SHA256,
            "1.2.840.113549.1.1.12" or "1.2.840.10045.4.3.3" => HashAlgorithmName.SHA384,
            "1.2.840.113549.1.1.13" or "1.2.840.10045.4.3.4" => HashAlgorithmName.SHA512,
            _ => throw new CrlException("CRL_SIGNATURE_ALGORITHM_UNSUPPORTED")
        };
        if (rsa && algorithm.HasData) algorithm.ReadNull();
        algorithm.ThrowIfNotEmpty(); reader.ThrowIfNotEmpty();
        if (rsa)
        {
            using var key = issuer.GetRSAPublicKey();
            Require(key is not null && key.KeySize is >= 2048 and <= 8192 &&
                key.VerifyData(signed.Body.Span, signed.Signature, hash, RSASignaturePadding.Pkcs1), "CRL_SIGNATURE_INVALID");
        }
        else
        {
            using var key = issuer.GetECDsaPublicKey();
            Require(key is not null && key.KeySize is 256 or 384 or 521 &&
                key.VerifyData(signed.Body.Span, signed.Signature, hash, DSASignatureFormat.Rfc3279DerSequence), "CRL_SIGNATURE_INVALID");
        }
    }

    private static string Serial(AsnReader reader)
    {
        var value = reader.ReadIntegerBytes().Span;
        Require(value.Length is > 0 and <= 21 && (value[0] & 0x80) == 0, "CRL_SERIAL_INVALID");
        if (value[0] == 0) value = value[1..];
        Require(value.Length is > 0 and <= 20, "CRL_SERIAL_INVALID");
        return Convert.ToHexStringLower(value);
    }

    private static DateTimeOffset Time(AsnReader reader) => reader.PeekTag().TagValue switch
    {
        (int)UniversalTagNumber.UtcTime => reader.ReadUtcTime(),
        (int)UniversalTagNumber.GeneralizedTime => reader.ReadGeneralizedTime(),
        _ => throw new CrlException("CRL_TIME_INVALID")
    };

    private sealed record Extension(string Oid, bool Critical, byte[] Value);

    private static List<Extension> Extensions(AsnReader reader)
    {
        var result = new List<Extension>(); var names = new HashSet<string>(StringComparer.Ordinal);
        while (reader.HasData)
        {
            Require(result.Count < 64, "CRL_EXTENSION_LIMIT");
            var item = reader.ReadSequence(); var oid = item.ReadObjectIdentifier();
            Require(names.Add(oid), "CRL_DUPLICATE_EXTENSION");
            var critical = item.HasData && item.PeekTag().HasSameClassAndValue(Asn1Tag.Boolean);
            if (critical) Require(item.ReadBoolean(), "CRL_INVALID");
            var value = item.ReadOctetString(); item.ThrowIfNotEmpty();
            result.Add(new(oid, critical, value));
        }
        Require(result.Count > 0, "CRL_INVALID");
        return result;
    }

    private static void CrlExtensions(AsnReader reader, X509Certificate2 issuer, X509Certificate2 certificate)
    {
        var values = Extensions(reader);
        Require(values.Any(value => value.Oid == AuthorityKeyIdentifier) && values.Any(value => value.Oid == CrlNumber), "CRL_REQUIRED_EXTENSION_MISSING");
        foreach (var value in values)
        {
            if (value.Oid == "2.5.29.28")
            {
                RequireApplicableScope(value, certificate);
                continue;
            }
            Require(!value.Critical, "CRL_CRITICAL_EXTENSION_UNSUPPORTED");
            Require(value.Oid is not ("2.5.29.27" or "2.5.29.46"), "CRL_SCOPE_UNSUPPORTED");
            if (value.Oid == AuthorityKeyIdentifier)
            {
                var data = new AsnReader(value.Value, AsnEncodingRules.DER); var authority = data.ReadSequence();
                var identifier = authority.ReadOctetString(new Asn1Tag(TagClass.ContextSpecific, 0));
                authority.ThrowIfNotEmpty(); data.ThrowIfNotEmpty();
                var subject = issuer.Extensions.OfType<X509SubjectKeyIdentifierExtension>().SingleOrDefault();
                Require(identifier.Length is > 0 and <= 64 && subject?.SubjectKeyIdentifier is not null && identifier.AsSpan().SequenceEqual(Convert.FromHexString(subject.SubjectKeyIdentifier)), "CRL_AUTHORITY_KEY_MISMATCH");
            }
            else if (value.Oid == CrlNumber)
            {
                var data = new AsnReader(value.Value, AsnEncodingRules.DER); var number = data.ReadIntegerBytes().Span;
                Require(number.Length <= 21 && (number[0] & 0x80) == 0 && (number.Length <= 20 || number[0] == 0), "CRL_NUMBER_INVALID");
                data.ThrowIfNotEmpty();
            }
        }
    }

    // RFC 5280 §§5.2.5, 6.3.3. Accept a single full-name URI and/or a certificate class.
    // A matching serial outside the signed scope cannot prove revocation either.
    private static void RequireApplicableScope(Extension extension, X509Certificate2 certificate)
    {
        const string unsupported = "CRL_SCOPE_UNSUPPORTED";
        Require(extension.Critical && extension.Value.Length <= 16384, unsupported);
        var data = new AsnReader(extension.Value, AsnEncodingRules.DER);
        var fields = data.ReadSequence();
        data.ThrowIfNotEmpty();
        Require(fields.HasData, unsupported);
        var nameTag = new Asn1Tag(TagClass.ContextSpecific, 0, true);
        if (fields.PeekTag() == nameTag)
        {
            var point = fields.ReadSequence(nameTag);
            var names = point.ReadSequence(nameTag);
            var uri = names.ReadCharacterString(UniversalTagNumber.IA5String, new Asn1Tag(TagClass.ContextSpecific, 6));
            names.ThrowIfNotEmpty();
            point.ThrowIfNotEmpty();
            var expected = WebsiteCrlDistributionPoint.Select(certificate, single: true);
            Require(expected is not null && expected.IsWellFormedOriginalString() &&
                string.Equals(expected.OriginalString, uri, StringComparison.Ordinal), unsupported);
        }
        if (fields.HasData)
        {
            var ca = certificate.Extensions.OfType<X509BasicConstraintsExtension>().SingleOrDefault()?.CertificateAuthority == true;
            var expected = new Asn1Tag(TagClass.ContextSpecific, ca ? 2 : 1);
            Require(fields.PeekTag() == expected && fields.ReadBoolean(expected), unsupported);
        }
        // Reject conflicting classes, partial reasons, indirect lists and attribute certificates.
        Require(!fields.HasData, unsupported);
    }

    private enum Reason { Unspecified, KeyCompromise, CaCompromise, AffiliationChanged, Superseded, CessationOfOperation, CertificateHold,
        RemoveFromCrl = 8, PrivilegeWithdrawn, AaCompromise }

    private static void EntryExtensions(AsnReader reader)
    {
        foreach (var value in Extensions(reader))
        {
            Require(!value.Critical, "CRL_CRITICAL_EXTENSION_UNSUPPORTED");
            Require(value.Oid != "2.5.29.29", "CRL_SCOPE_UNSUPPORTED");
            if (value.Oid == "2.5.29.21")
            {
                var data = new AsnReader(value.Value, AsnEncodingRules.DER); var reason = data.ReadEnumeratedValue<Reason>();
                Require(Enum.IsDefined(reason) && reason != Reason.RemoveFromCrl, "CRL_REASON_UNSUPPORTED");
                data.ThrowIfNotEmpty();
            }
        }
    }

    private static void Require(bool condition, string error) { if (!condition) throw new CrlException(error); }
    private sealed class CrlException(string error) : Exception(error);
}
