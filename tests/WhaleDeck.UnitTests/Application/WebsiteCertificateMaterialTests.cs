using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using WhaleDeck.Application.Sites;

namespace WhaleDeck.UnitTests.Application;

public sealed class WebsiteCertificateMaterialTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 14, 0, 0, 0, TimeSpan.Zero);
    private sealed class Clock : TimeProvider { public override DateTimeOffset GetUtcNow() => Now; }

    [Theory]
    [InlineData(WebsiteCertificateKeyAlgorithm.EcdsaP256, "ECDSA", 256)]
    [InlineData(WebsiteCertificateKeyAlgorithm.EcdsaP384, "ECDSA", 384)]
    [InlineData(WebsiteCertificateKeyAlgorithm.Rsa2048, "RSA", 2048)]
    [InlineData(WebsiteCertificateKeyAlgorithm.Rsa3072, "RSA", 3072)]
    public void GeneratedMaterialHasMatchingKeyAndRoundTrips(WebsiteCertificateKeyAlgorithm algorithm, string name, int bits)
    {
        using var material = WebsiteCertificateMaterial.CreateSelfSigned(["example.test", "127.0.0.1", "::1"], algorithm, 30, new Clock());
        Assert.Equal(name, material.Information.KeyAlgorithm);
        Assert.Equal(bits, material.Information.KeyBits);
        Assert.False(material.Information.TrustValidated);
        material.CheckHostnameAndTime("EXAMPLE.TEST", Now);
        material.CheckHostnameAndTime("127.0.0.1", Now);
        material.CheckHostnameAndTime("::1", Now);
        var key = material.ExportPkcs8PrivateKey();
        try
        {
            using var imported = WebsiteCertificateMaterial.ImportPem(material.ExportCertificateChainPem(),
                PemEncoding.WriteString("PRIVATE KEY", key));
            Assert.Equal(material.Information.Sha256, imported.Information.Sha256);
            Assert.Equal(material.Information.ChainSha256, imported.Information.ChainSha256);
            imported.CheckHostnameAndTime("example.test", Now);
        }
        finally { CryptographicOperations.ZeroMemory(key); }
    }

    [Fact]
    public void NamesAreCanonicalAndCallerMutationCannotAlterTheCertificate()
    {
        var names = new[] { "例子.测试", "*.Example.TEST.", "127.0.0.1" };
        using var material = WebsiteCertificateMaterial.CreateSelfSigned(names, WebsiteCertificateKeyAlgorithm.EcdsaP256, 30, new Clock());
        names[0] = "changed.test";
        Assert.Equal(["*.example.test", "xn--fsqu00a.xn--0zwm56d"], material.Information.DnsNames);
        Assert.Throws<NotSupportedException>(() => ((IList<string>)material.Information.DnsNames)[0] = "changed.test");
        material.CheckHostnameAndTime("例子.测试", Now);
        material.CheckHostnameAndTime("one.example.test", Now);
        Reject("WEBSITE_CERTIFICATE_HOST_MISMATCH", () => material.CheckHostnameAndTime("two.one.example.test", Now));
        Reject("WEBSITE_CERTIFICATE_HOST_MISMATCH", () => material.CheckHostnameAndTime("example.test", Now));
    }

    [Theory]
    [InlineData("http://example.test")]
    [InlineData("example.test:443")]
    [InlineData("example.test\n")]
    [InlineData("example.test;other")]
    [InlineData("a.*.example.test")]
    [InlineData("*.test")]
    [InlineData("127.1")]
    [InlineData("0177.0.0.1")]
    [InlineData("::ffff:127.0.0.1")]
    [InlineData("fe80::1%2")]
    [InlineData("[::1]")]
    [InlineData("0.0.0.0")]
    [InlineData("::")]
    [InlineData("")]
    public void NamesMustBeLiteralDnsOrUsableUnscopedIp(string value) =>
        Reject("WEBSITE_CERTIFICATE_INPUT_INVALID", () => WebsiteCertificateMaterial.CreateSelfSigned(
            [value], WebsiteCertificateKeyAlgorithm.EcdsaP256, 30, new Clock()));

    [Fact]
    public void DuplicateNamesAndUnboundedRequestsAreRejectedBeforeGeneration()
    {
        foreach (var names in new[] { Array.Empty<string>(), ["Example.test", "example.test."],
                     Enumerable.Range(0, 101).Select(n => $"s{n}.example.test").ToArray() })
            Reject("WEBSITE_CERTIFICATE_INPUT_INVALID", () => WebsiteCertificateMaterial.CreateSelfSigned(
                names, WebsiteCertificateKeyAlgorithm.EcdsaP256, 30, new Clock()));
        foreach (var days in new[] { 0, 826 })
            Reject("WEBSITE_CERTIFICATE_INPUT_INVALID", () => WebsiteCertificateMaterial.CreateSelfSigned(
                ["example.test"], WebsiteCertificateKeyAlgorithm.EcdsaP256, days, new Clock()));
        Reject("WEBSITE_CERTIFICATE_INPUT_INVALID", () => WebsiteCertificateMaterial.CreateSelfSigned(
            ["example.test"], (WebsiteCertificateKeyAlgorithm)999, 30, new Clock()));
    }

    [Fact]
    public void ExpiredAndFutureCertificatesCanBeInspectedButFailTheTimeCheck()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        foreach (var future in new[] { false, true })
        {
            using var certificate = Request(key).CreateSelfSigned(
                future ? Now.AddDays(1) : Now.AddDays(-2), future ? Now.AddDays(2) : Now.AddDays(-1));
            using var material = WebsiteCertificateMaterial.ImportPem(certificate.ExportCertificatePem(), key.ExportPkcs8PrivateKeyPem());
            Reject(future ? "WEBSITE_CERTIFICATE_NOT_YET_VALID" : "WEBSITE_CERTIFICATE_EXPIRED",
                () => material.CheckHostnameAndTime("example.test", Now));
        }
    }

    [Fact]
    public void CommonNameCannotReplaceSubjectAlternativeName()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var certificate = Request(key, san: false).CreateSelfSigned(Now.AddDays(-1), Now.AddDays(1));
        Reject("WEBSITE_CERTIFICATE_SAN_REQUIRED", () => WebsiteCertificateMaterial.ImportPem(
            certificate.ExportCertificatePem(), key.ExportPkcs8PrivateKeyPem()));
    }

    [Theory]
    [InlineData(true, "1.3.6.1.5.5.7.3.1", "WEBSITE_CERTIFICATE_CA_NOT_SERVER")]
    [InlineData(false, "1.3.6.1.5.5.7.3.2", "WEBSITE_CERTIFICATE_SERVER_USAGE_REQUIRED")]
    public void CaAndClientOnlyCertificatesCannotBeTreatedAsServerCertificates(bool ca, string purpose, string code)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var certificate = Request(key, ca: ca, purpose: purpose).CreateSelfSigned(Now.AddDays(-1), Now.AddDays(1));
        Reject(code, () => WebsiteCertificateMaterial.ImportPem(certificate.ExportCertificatePem(), key.ExportPkcs8PrivateKeyPem()));
    }

    [Fact]
    public void WeakRsaKeyIsRejected()
    {
        using var key = RSA.Create(1024);
        var request = new CertificateRequest("CN=example.test", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var san = new SubjectAlternativeNameBuilder(); san.AddDnsName("example.test"); request.CertificateExtensions.Add(san.Build());
        using var certificate = request.CreateSelfSigned(Now.AddDays(-1), Now.AddDays(1));
        Reject("WEBSITE_CERTIFICATE_KEY_UNSUPPORTED", () => WebsiteCertificateMaterial.ImportPem(
            certificate.ExportCertificatePem(), key.ExportPkcs8PrivateKeyPem()));
    }

    [Fact]
    public void OversizedCertificatePublicKeyIsRefusedBeforePrivateKeyImport()
    {
        using var oversized = RSA.Create();
        oversized.ImportParameters(new RSAParameters { Modulus = Enumerable.Repeat((byte)0xd3, 1280).ToArray(), Exponent = [1, 0, 1] });
        using var signer = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=example.test", oversized, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var san = new SubjectAlternativeNameBuilder(); san.AddDnsName("example.test"); request.CertificateExtensions.Add(san.Build());
        using var certificate = request.Create(new X500DistinguishedName("CN=private QA issuer"),
            X509SignatureGenerator.CreateForECDsa(signer), Now.AddDays(-1), Now.AddDays(1), [1, 2, 3]);
        Reject("WEBSITE_CERTIFICATE_KEY_UNSUPPORTED", () => WebsiteCertificateMaterial.ImportPem(
            certificate.ExportCertificatePem(), signer.ExportPkcs8PrivateKeyPem()));
    }

    [Fact]
    public void TrailingDerAndOversizedEcScalarCannotReachTheKeyProvider()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var certificate = Request(key).CreateSelfSigned(Now.AddDays(-1), Now.AddDays(1));
        var pkcs8 = key.ExportPkcs8PrivateKey();
        var trailing = pkcs8.Concat(new byte[] { 5, 0 }).ToArray();
        try
        {
            Reject("WEBSITE_CERTIFICATE_MATERIAL_INVALID", () => WebsiteCertificateMaterial.ImportPem(
                certificate.ExportCertificatePem(), PemEncoding.WriteString("PRIVATE KEY", trailing)));
            Reject("WEBSITE_CERTIFICATE_MATERIAL_INVALID", () => WebsiteCertificateMaterial.ImportPkcs8(certificate.ExportCertificatePem(), trailing));
        }
        finally { CryptographicOperations.ZeroMemory(pkcs8); CryptographicOperations.ZeroMemory(trailing); }
        var scalar = new AsnWriter(AsnEncodingRules.DER);
        using (scalar.PushSequence()) { scalar.WriteInteger(1); scalar.WriteOctetString(new byte[67]); }
        var privateKey = new AsnWriter(AsnEncodingRules.DER);
        using (privateKey.PushSequence())
        {
            privateKey.WriteInteger(0);
            using (privateKey.PushSequence())
            {
                privateKey.WriteObjectIdentifier("1.2.840.10045.2.1");
                privateKey.WriteObjectIdentifier("1.2.840.10045.3.1.7");
            }
            privateKey.WriteOctetString(scalar.Encode());
        }
        Reject("WEBSITE_CERTIFICATE_KEY_UNSUPPORTED", () => WebsiteCertificateMaterial.ImportPem(
            certificate.ExportCertificatePem(), PemEncoding.WriteString("PRIVATE KEY", privateKey.Encode())));
        Reject("WEBSITE_CERTIFICATE_KEY_UNSUPPORTED", () => WebsiteCertificateMaterial.ImportPkcs8(certificate.ExportCertificatePem(), privateKey.Encode()));
    }

    [Fact]
    public void WrongKeyAndAdditionalPemItemsAreRejectedWithoutEchoingInput()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var certificate = Request(key).CreateSelfSigned(Now.AddDays(-1), Now.AddDays(1));
        var publicPem = certificate.ExportCertificatePem(); var privatePem = key.ExportPkcs8PrivateKeyPem();
        Reject("WEBSITE_CERTIFICATE_MATERIAL_INVALID", () => WebsiteCertificateMaterial.ImportPem(publicPem, other.ExportPkcs8PrivateKeyPem()));
        foreach (var value in new[] { privatePem + "\n" + privatePem, "not-whitespace\n" + privatePem,
                     privatePem + "\ntrailing-data", publicPem + "\n" + privatePem })
            Reject("WEBSITE_CERTIFICATE_INPUT_INVALID", () => WebsiteCertificateMaterial.ImportPem(publicPem, value));
        Reject("WEBSITE_CERTIFICATE_INPUT_INVALID", () => WebsiteCertificateMaterial.ImportPem("text\n" + publicPem, privatePem));
        Reject("WEBSITE_CERTIFICATE_INPUT_INVALID", () => WebsiteCertificateMaterial.ImportPem(publicPem,
            new string('x', WebsiteCertificateMaterial.MaximumKeyPemCharacters + 1)));
        Reject("WEBSITE_CERTIFICATE_CHAIN_INVALID", () => WebsiteCertificateMaterial.ImportPem(publicPem + "\n" + publicPem, privatePem));
    }

    [Fact]
    public void JsonAndDiagnosticTextContainNoPrivateMaterialAndTlsCopyOwnsItsKey()
    {
        var material = WebsiteCertificateMaterial.CreateSelfSigned(["example.test"], WebsiteCertificateKeyAlgorithm.EcdsaP256, 30, new Clock());
        var json = JsonSerializer.Serialize(material);
        Assert.Contains(material.Information.Sha256, json);
        Assert.DoesNotContain("PRIVATE KEY", json);
        Assert.DoesNotContain("BEGIN", json);
        Assert.Equal("Website certificate [private material redacted]", material.ToString());
        using var tls = material.CreateTlsCertificate();
        material.Dispose(); material.Dispose();
        using var key = tls.GetECDsaPrivateKey(); Assert.NotNull(key);
        var data = RandomNumberGenerator.GetBytes(32);
        var signature = key.SignData(data, HashAlgorithmName.SHA256);
        using var publicKey = tls.GetECDsaPublicKey(); Assert.True(publicKey!.VerifyData(data, signature, HashAlgorithmName.SHA256));
        Assert.Throws<ObjectDisposedException>(() => material.ExportPkcs8PrivateKey());
        Assert.Throws<ObjectDisposedException>(() => material.CreateTlsCertificate());
    }

    private static CertificateRequest Request(ECDsa key, bool san = true, bool ca = false, string purpose = "1.3.6.1.5.5.7.3.1")
    {
        var request = new CertificateRequest("CN=example.test", key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(ca, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new(purpose) }, false));
        if (san) { var names = new SubjectAlternativeNameBuilder(); names.AddDnsName("example.test"); request.CertificateExtensions.Add(names.Build()); }
        return request;
    }

    private static void Reject(string code, Action action)
    {
        var error = Assert.Throws<WebsiteCertificateException>(action);
        Assert.Equal(code, error.Code); Assert.Equal(code, error.Message); Assert.Null(error.InnerException);
        Assert.DoesNotContain("BEGIN", error.ToString());
    }
}
