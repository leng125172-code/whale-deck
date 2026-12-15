using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using WhaleDeck.Application.Sites;

namespace WhaleDeck.UnitTests.Application;

public sealed class WebsiteCertificateChainCheckTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 15, 0, 0, 0, TimeSpan.Zero);
    private sealed class Clock : TimeProvider { public override DateTimeOffset GetUtcNow() => Now; }
    private sealed record PublicChain(string LeafPem, string RootPem, string LeafSha256);

    [Fact]
    public void PublicChainCanBeCheckedWithoutLoadingAPrivateKey()
    {
        var input = CreateChain();
        var report = new WebsiteCertificateChainCheck(new Clock()).Check(input.LeafPem + input.RootPem);
        Assert.Equal(input.LeafSha256, report.LeafSha256);
        Assert.Equal(Now, report.CheckedAtUtc);
        Assert.Equal("System", report.TrustStore);
        Assert.Equal("Offline", report.RevocationMode);
        Assert.False(report.NetworkChecksPerformed);
        Assert.False(report.HostnameChecked);
        Assert.Equal(input.LeafSha256, report.BuiltChainSha256[0]);
    }

    [Fact]
    public void AnIncludedIssuerDoesNotBecomeASystemTrustAnchor()
    {
        var input = CreateChain();
        var report = new WebsiteCertificateChainCheck(new Clock()).Check(input.LeafPem + input.RootPem);
        Assert.False(report.SystemChainTrusted);
        Assert.Contains(report.TrustErrors, value => value.Contains("UntrustedRoot", StringComparison.Ordinal));
        Assert.Equal("Unknown", report.RevocationStatus);
    }

    [Fact]
    public void SelfSignedMaterialIsNotReportedAsTrustedOrRevocationClean()
    {
        using var material = WebsiteCertificateMaterial.CreateSelfSigned(["chain-check.test"],
            WebsiteCertificateKeyAlgorithm.EcdsaP256, 30, new Clock());
        var report = new WebsiteCertificateChainCheck(new Clock()).Check(material.ExportCertificateChainPem());
        Assert.False(report.SystemChainTrusted);
        Assert.Equal("Unknown", report.RevocationStatus);
        Assert.False(material.Information.TrustValidated);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ExpiredAndNotYetValidLeavesFailTheChainCheck(bool future)
    {
        var input = CreateChain(future ? Now.AddDays(1) : Now.AddDays(-2), future ? Now.AddDays(2) : Now.AddDays(-1));
        var report = new WebsiteCertificateChainCheck(new Clock()).Check(input.LeafPem + input.RootPem);
        Assert.False(report.SystemChainTrusted);
        Assert.Contains(report.TrustErrors, value => value.Contains("NotTimeValid", StringComparison.Ordinal));
        Assert.NotEqual("GoodFromCache", report.RevocationStatus);
    }

    [Fact]
    public void AMatchingIssuerNameDoesNotMakeATamperedSignatureValid()
    {
        var input = CreateChain();
        using var certificate = X509Certificate2.CreateFromPem(input.LeafPem);
        var bytes = certificate.RawData;
        bytes[^1] ^= 1;
        var report = new WebsiteCertificateChainCheck(new Clock()).Check(PemEncoding.WriteString("CERTIFICATE", bytes) + "\n" + input.RootPem);
        Assert.False(report.SystemChainTrusted);
        Assert.Contains(report.TrustErrors, value => value.Contains("NotSignatureValid", StringComparison.Ordinal));
    }

    [Fact]
    public void AMissingIssuerIsReportedWithoutInventingATrustedChain()
    {
        var report = new WebsiteCertificateChainCheck(new Clock()).Check(CreateChain().LeafPem);
        Assert.False(report.SystemChainTrusted);
        Assert.Contains(report.TrustErrors, value => value.Contains("PartialChain", StringComparison.Ordinal));
        Assert.Equal("Unknown", report.RevocationStatus);
    }

    [Fact]
    public void CaCertificatesAndClientOnlyLeavesAreNotServerCertificates()
    {
        var input = CreateChain();
        Reject("WEBSITE_CERTIFICATE_CA_NOT_SERVER", () => new WebsiteCertificateChainCheck(new Clock()).Check(input.RootPem));
        var client = CreateChain(clientOnly: true);
        Reject("WEBSITE_CERTIFICATE_SERVER_USAGE_REQUIRED", () =>
            new WebsiteCertificateChainCheck(new Clock()).Check(client.LeafPem + client.RootPem));
    }

    [Fact]
    public void DuplicateAndUnrelatedIssuerCertificatesAreRejected()
    {
        var first = CreateChain();
        var second = CreateChain();
        var checker = new WebsiteCertificateChainCheck(new Clock());
        Reject("WEBSITE_CERTIFICATE_CHAIN_INVALID", () => checker.Check(first.LeafPem + first.RootPem + first.RootPem));
        Reject("WEBSITE_CERTIFICATE_CHAIN_INVALID", () => checker.Check(first.LeafPem + second.RootPem));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("unrelated text")]
    [InlineData("-----BEGIN PRIVATE KEY-----\nAQID\n-----END PRIVATE KEY-----")]
    public void NonCertificateInputIsRejected(string? text) =>
        Reject("WEBSITE_CERTIFICATE_INPUT_INVALID", () => new WebsiteCertificateChainCheck(new Clock()).Check(text!));

    [Fact]
    public void ChainLengthSizeAndTrailingMaterialLimitsAreKept()
    {
        var input = CreateChain();
        var checker = new WebsiteCertificateChainCheck(new Clock());
        Reject("WEBSITE_CERTIFICATE_INPUT_INVALID", () => checker.Check(new string('x', WebsiteCertificateMaterial.MaximumChainPemCharacters + 1)));
        Reject("WEBSITE_CERTIFICATE_INPUT_INVALID", () => checker.Check(string.Concat(Enumerable.Repeat(input.LeafPem, 17))));
        Reject("WEBSITE_CERTIFICATE_INPUT_INVALID", () => checker.Check(input.LeafPem + "\nprivate input marker"));
    }

    [Fact]
    public void NativeFailureDetailsAreNotIncludedInTheException()
    {
        var error = Assert.Throws<WebsiteCertificateException>(() => new WebsiteCertificateChainCheck(new Clock())
            .Check("-----BEGIN CERTIFICATE-----\nAQID\n-----END CERTIFICATE-----"));
        Assert.Equal("WEBSITE_CERTIFICATE_CHAIN_CHECK_FAILED", error.Code);
        Assert.Equal(error.Code, error.Message);
        Assert.Null(error.InnerException);
    }

    [Fact]
    public void CancellationDoesNotBecomeACertificateFailure()
    {
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Assert.Throws<OperationCanceledException>(() => new WebsiteCertificateChainCheck(new Clock()).Check("not parsed", cancelled.Token));
    }

    [Fact]
    public void ReportCollectionsCannotBeChangedByTheCaller()
    {
        var input = CreateChain();
        var report = new WebsiteCertificateChainCheck(new Clock()).Check(input.LeafPem + input.RootPem);
        Assert.Throws<NotSupportedException>(() => ((IList<string>)report.TrustErrors)[0] = "NoError");
        Assert.Throws<NotSupportedException>(() => ((IList<string>)report.BuiltChainSha256)[0] = "changed");
    }

    private static PublicChain CreateChain(DateTimeOffset? notBefore = null, DateTimeOffset? notAfter = null, bool clientOnly = false)
    {
        using var issuerKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var leafKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var issuer = new CertificateRequest("CN=chain-check-" + Guid.NewGuid().ToString("N"), issuerKey, HashAlgorithmName.SHA256);
        issuer.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        issuer.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
        issuer.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(issuer.PublicKey, false));
        using var root = issuer.CreateSelfSigned(Now.AddDays(-30), Now.AddDays(30));
        var request = new CertificateRequest("CN=chain-check.test", leafKey, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection {
            new(clientOnly ? "1.3.6.1.5.5.7.3.2" : "1.3.6.1.5.5.7.3.1") }, false));
        var san = new SubjectAlternativeNameBuilder();
        san.AddDnsName("chain-check.test");
        request.CertificateExtensions.Add(san.Build());
        using var leaf = request.Create(root, notBefore ?? Now.AddDays(-1), notAfter ?? Now.AddDays(1), RandomNumberGenerator.GetBytes(16));
        return new(leaf.ExportCertificatePem() + "\n", root.ExportCertificatePem() + "\n",
            leaf.GetCertHashString(HashAlgorithmName.SHA256).ToLowerInvariant());
    }

    private static void Reject(string code, Action action) =>
        Assert.Equal(code, Assert.Throws<WebsiteCertificateException>(action).Code);
}
