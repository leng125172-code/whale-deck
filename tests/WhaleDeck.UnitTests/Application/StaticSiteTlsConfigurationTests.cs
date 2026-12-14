using System.Text.Json;
using WhaleDeck.Application.Sites;

namespace WhaleDeck.UnitTests.Application;

public sealed class StaticSiteTlsConfigurationTests
{
    private static readonly Guid First = Guid.Parse("11111111-1111-4111-8111-111111111111");
    private static readonly Guid Second = Guid.Parse("22222222-2222-4222-8222-222222222222");
    private static readonly Guid CertificateId = Guid.Parse("33333333-3333-4333-8333-333333333333");
    private static readonly SiteListener Http = new("127.0.0.1", 18080);
    private static readonly SiteListener Https = new("127.0.0.1", 18443);

    [Fact]
    public void EmptyTlsSelectionPreservesTheExactHttpGenerationAndInclude()
    {
        var runtime = Runtime(new StaticSiteDefinition(First, [Http], ["one.example"]));
        var tls = StaticSiteTlsConfiguration.Create(runtime, [], DateTimeOffset.UtcNow);
        Assert.Equal(runtime.Generation, tls.Generation);
        Assert.Equal(runtime.Include, tls.Include);
        Assert.DoesNotContain("ssl_", tls.Include, StringComparison.Ordinal);
    }

    [Fact]
    public void HttpAndHttpsCoexistWithGeneratedRevisionPathsAndNoPrivateMaterial()
    {
        using var material = Certificate("one.example", "alias.example");
        var runtime = Runtime(new StaticSiteDefinition(First, [Http, Https], ["one.example", "alias.example"]));
        var tls = StaticSiteTlsConfiguration.Create(runtime, [Selection(First, material)], DateTimeOffset.UtcNow);
        Assert.Contains("listen 0.0.0.0:20000;", tls.Include, StringComparison.Ordinal);
        Assert.Contains("listen 0.0.0.0:20001 ssl;", tls.Include, StringComparison.Ordinal);
        Assert.Contains("listen 0.0.0.0:20001 ssl default_server;", tls.Include, StringComparison.Ordinal);
        Assert.Contains("ssl_reject_handshake on;", tls.Include, StringComparison.Ordinal);
        Assert.Contains("ssl_protocols TLSv1.2 TLSv1.3;", tls.Include, StringComparison.Ordinal);
        var certificate = Assert.Single(tls.Bindings).Certificate;
        Assert.Contains("ssl_certificate " + certificate.Directory + "/fullchain.pem;", tls.Include, StringComparison.Ordinal);
        Assert.Contains(CertificateId.ToString("N") + "/1-" + certificate.PublicSha256, certificate.Directory, StringComparison.Ordinal);
        Assert.DoesNotContain("PRIVATE KEY", JsonSerializer.Serialize(tls), StringComparison.Ordinal);
        Assert.DoesNotContain("BEGIN CERTIFICATE", tls.Include, StringComparison.Ordinal);
        Assert.DoesNotContain("return 301", tls.Include, StringComparison.Ordinal);
        Assert.DoesNotContain("Strict-Transport-Security", tls.Include, StringComparison.Ordinal);
        Assert.NotEqual(runtime.Generation, tls.Generation);
        Assert.Contains(tls.Generation, tls.Include, StringComparison.Ordinal);
        Assert.False(material.Information.TrustValidated);
    }

    [Fact]
    public void AllAliasesMustMatchAndExpiredOrNotYetValidCertificatesAreRejected()
    {
        using var material = Certificate("one.example");
        var aliases = Runtime(new StaticSiteDefinition(First, [Https], ["one.example", "other.example"]));
        Assert.Equal("WEBSITE_CERTIFICATE_HOST_MISMATCH", Assert.Throws<WebsiteCertificateException>(() =>
            StaticSiteTlsConfiguration.Create(aliases, [Selection(First, material)], DateTimeOffset.UtcNow)).Code);
        var runtime = Runtime(new StaticSiteDefinition(First, [Https], ["one.example"]));
        Assert.Equal("WEBSITE_CERTIFICATE_EXPIRED", Assert.Throws<WebsiteCertificateException>(() =>
            StaticSiteTlsConfiguration.Create(runtime, [Selection(First, material)], material.Information.NotAfterUtc)).Code);
        Assert.Equal("WEBSITE_CERTIFICATE_NOT_YET_VALID", Assert.Throws<WebsiteCertificateException>(() =>
            StaticSiteTlsConfiguration.Create(runtime, [Selection(First, material)], material.Information.NotBeforeUtc.AddTicks(-1))).Code);
    }

    [Fact]
    public void SharedSocketsCannotMixHttpAndHttpsAcrossNames()
    {
        using var material = Certificate("one.example", "other.example");
        var runtime = Runtime(new StaticSiteDefinition(First, [Https], ["one.example"]), new(Second, [Https], ["other.example"]));
        Assert.Throws<ArgumentException>(() => StaticSiteTlsConfiguration.Create(runtime,
            [Selection(First, material)], DateTimeOffset.UtcNow));
        var tls = StaticSiteTlsConfiguration.Create(runtime,
            [Selection(First, material), Selection(Second, material)], DateTimeOffset.UtcNow);
        Assert.Same(tls.Bindings[0].Certificate, tls.Bindings[1].Certificate);
        Assert.Equal(runtime.TopologySha256, tls.Runtime.TopologySha256);
    }

    [Fact]
    public void DifferentHostAddressesUsingTheSamePortCanUseDifferentProtocols()
    {
        using var material = Certificate("one.example");
        var runtime = Runtime(new StaticSiteDefinition(First, [Https], ["one.example"]),
            new(Second, [new("127.0.0.2", Https.Port)], ["other.example"]));
        var tls = StaticSiteTlsConfiguration.Create(runtime, [Selection(First, material)], DateTimeOffset.UtcNow);
        Assert.Contains("listen 0.0.0.0:20000 ssl;", tls.Include, StringComparison.Ordinal);
        Assert.Contains("listen 0.0.0.0:20001;", tls.Include, StringComparison.Ordinal);
    }

    [Fact]
    public void NamedIpDefaultUsesIpSanAndCanonicalIpv6Names()
    {
        using var material = Certificate("::1");
        var socket = new SiteListener("::1", 18443);
        var runtime = Runtime(new StaticSiteDefinition(First, [socket], ["::1"], true));
        var tls = StaticSiteTlsConfiguration.Create(runtime,
            [Selection(First, material) with { Listeners = [new("0:0:0:0:0:0:0:1", 18443)] }], DateTimeOffset.UtcNow);
        Assert.Contains("server_name [::1];", tls.Include, StringComparison.Ordinal);
        Assert.Contains("listen 0.0.0.0:20000 ssl default_server;", tls.Include, StringComparison.Ordinal);
        Assert.DoesNotContain("ssl_reject_handshake", tls.Include, StringComparison.Ordinal);
        Assert.Throws<ArgumentException>(() => StaticSiteTlsConfiguration.Create(
            Runtime(new StaticSiteDefinition(First, [Https], [], true)), [Selection(First, material)], DateTimeOffset.UtcNow));
    }

    [Fact]
    public void CallersCannotMutateTheSnapshotAndDisposingTheirKeyDoesNotBreakThePublicPlan()
    {
        var material = Certificate("one.example");
        var listeners = new[] { Https };
        var selections = new[] { Selection(First, material) with { Listeners = listeners } };
        var tls = StaticSiteTlsConfiguration.Create(Runtime(new StaticSiteDefinition(First, [Https], ["one.example"])), selections, DateTimeOffset.UtcNow);
        var include = tls.Include;
        listeners[0] = Http; selections[0] = Selection(Second, material); material.Dispose();
        Assert.Equal(Https, Assert.Single(Assert.Single(tls.Bindings).Listeners));
        Assert.Equal(include, StaticSiteNginxConfiguration.RenderTls(tls, tls.Generation));
        Assert.Throws<NotSupportedException>(() => ((IList<StaticSiteTlsBinding>)tls.Bindings).Clear());
        Assert.Throws<NotSupportedException>(() => ((IList<SiteListener>)tls.Bindings[0].Listeners).Clear());
    }

    [Fact]
    public void CertificateRotationChangesTheGenerationButPreservesTheSocketAllocation()
    {
        using var material = Certificate("one.example");
        using var replacement = Certificate("one.example");
        var runtime = Runtime(new StaticSiteDefinition(First, [Https], ["one.example"]));
        var first = StaticSiteTlsConfiguration.Create(runtime, [Selection(First, material)], DateTimeOffset.UtcNow);
        var second = StaticSiteTlsConfiguration.Create(runtime,
            [Selection(First, replacement) with { CertificateVersion = 2 }], DateTimeOffset.UtcNow);
        Assert.NotEqual(first.Generation, second.Generation);
        Assert.NotEqual(first.Bindings[0].Certificate.Directory, second.Bindings[0].Certificate.Directory);
        Assert.Equal(first.Runtime.Bindings, second.Runtime.Bindings);
        Assert.Equal(first.Runtime.TopologySha256, second.Runtime.TopologySha256);
    }

    [Fact]
    public void ACertificateRevisionCannotHaveTwoDifferentContents()
    {
        using var material = Certificate("one.example", "other.example");
        using var replacement = Certificate("one.example", "other.example");
        Assert.Throws<ArgumentException>(() => StaticSiteTlsConfiguration.Create(
            Runtime(new StaticSiteDefinition(First, [Https], ["one.example"]), new(Second, [Https], ["other.example"])),
            [Selection(First, material), Selection(Second, replacement)], DateTimeOffset.UtcNow));
    }

    [Fact]
    public void CanonicalOrderingProducesAnIdenticalGeneration()
    {
        using var material = Certificate("one.example", "other.example");
        var first = new StaticSiteDefinition(First, [Https, Http], ["one.example"]);
        var second = new StaticSiteDefinition(Second, [Https], ["other.example"]);
        var now = DateTimeOffset.UtcNow;
        var a = StaticSiteTlsConfiguration.Create(Runtime(first, second),
            [Selection(Second, material), Selection(First, material)], now);
        var b = StaticSiteTlsConfiguration.Create(Runtime(second, first with { Listeners = [Http, Https] }),
            [Selection(First, material), Selection(Second, material)], now);
        Assert.Equal(a.Generation, b.Generation);
        Assert.Equal(a.Include, b.Include);
    }

    [Fact]
    public void UnregisteredSitesSocketsAndInvalidSelectionsAreRejected()
    {
        using var material = Certificate("one.example");
        var runtime = Runtime(new StaticSiteDefinition(First, [Https], ["one.example"]));
        var selection = Selection(First, material);
        SiteTlsSelection[] invalid = [selection with { SiteId = Second }, selection with { Listeners = [Http] },
            selection with { Listeners = [] }, selection with { Listeners = [Https, Https] },
            selection with { CertificateId = Guid.Empty }, selection with { CertificateVersion = 0 },
            selection with { CertificateVersion = -1 }, selection with { Listeners = [new("localhost", 18443)] },
            selection with { Listeners = null! }, selection with { Material = null! }, null!];
        foreach (var value in invalid)
            Assert.Throws<ArgumentException>(() => StaticSiteTlsConfiguration.Create(runtime, [value], DateTimeOffset.UtcNow));
        Assert.Throws<ArgumentException>(() => StaticSiteTlsConfiguration.Create(runtime, [selection, selection], DateTimeOffset.UtcNow));
        Assert.Throws<ArgumentException>(() => StaticSiteTlsConfiguration.Create(runtime,
            Enumerable.Repeat(selection, 513).ToArray(), DateTimeOffset.UtcNow));
        Assert.Throws<ArgumentNullException>(() => StaticSiteTlsConfiguration.Create(null!, [], DateTimeOffset.UtcNow));
        Assert.Throws<ArgumentNullException>(() => StaticSiteTlsConfiguration.Create(runtime, null!, DateTimeOffset.UtcNow));
    }

    private static StaticSiteRuntimePlan Runtime(params StaticSiteDefinition[] sites) =>
        StaticSiteRuntimePlan.Create(StaticSiteConfiguration.Create(sites, []));
    private static SiteTlsSelection Selection(Guid site, WebsiteCertificateMaterial material) => new(site, [Https], CertificateId, 1, material);
    private static WebsiteCertificateMaterial Certificate(params string[] names) =>
        WebsiteCertificateMaterial.CreateSelfSigned(names, WebsiteCertificateKeyAlgorithm.EcdsaP256, 1, TimeProvider.System);
}
