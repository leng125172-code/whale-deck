using System.Runtime.CompilerServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using WhaleDeck.Agent.Sites;
using WhaleDeck.Application.Sites;

namespace WhaleDeck.UnitTests.Agent;

[SupportedOSPlatform("linux")]
public sealed class SiteTlsCertificateStoreTests
{
    private static readonly string[] ConcurrentStates = ["Present", "Stored"];

    [Fact]
    public async Task DifferentSitesCanKeepTwoRevisionsOfTheSameCertificateDuringRotation()
    {
        using var fixture = new Fixture(); var peer = Guid.NewGuid();
        using var replacement = WebsiteCertificateMaterial.CreateSelfSigned(["other.test"], WebsiteCertificateKeyAlgorithm.EcdsaP256, 1, TimeProvider.System);
        var listener = fixture.Plan.HostConfiguration.Sites.Single().Listeners;
        var runtime = StaticSiteRuntimePlan.Create(StaticSiteConfiguration.Create([
            new(fixture.Site, listener, ["delivery.test"]), new(peer, listener, ["other.test"])], []));
        var config = StaticSiteTlsConfiguration.Create(runtime, [new(fixture.Site, listener, fixture.Binding.CertificateId, 1, fixture.Material),
            new(peer, listener, fixture.Binding.CertificateId, 2, replacement)], fixture.Clock.Now);
        var plan = runtime.WithTlsReferences(config.Bindings.Select(binding => new SiteTlsReferenceBinding(binding.SiteId,
            new(binding.Certificate.Id, binding.Certificate.Version, binding.Certificate.PublicSha256, binding.Listeners))).ToArray());
        foreach (var selected in config.Bindings)
        {
            var expected = fixture.Binding with { TargetGeneration = plan.Generation, CertificateVersion = selected.Certificate.Version,
                PublicSha256 = selected.Certificate.PublicSha256 };
            var envelope = fixture.Cipher.Seal(expected, selected.SiteId == fixture.Site ? fixture.Material : replacement, fixture.Clock);
            var receipt = await fixture.Store.StageAsync(expected, envelope, plan, fixture.Cipher, fixture.Clock, Allow, default);
            Assert.Equal("Stored", receipt.State);
        }
        Assert.Equal(2, Directory.EnumerateFiles(fixture.Root, "privkey.pem", SearchOption.AllDirectories).Count());
    }

    [Fact]
    public async Task LateRevocationCleansAnAllowedCertificateChainLargerThanTheOrdinaryJournalLimit()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=delivery.test", key, HashAlgorithmName.SHA256);
        var names = new SubjectAlternativeNameBuilder(); names.AddDnsName("delivery.test");
        request.CertificateExtensions.Add(names.Build());
        request.CertificateExtensions.Add(new X509Extension("1.3.6.1.4.1.55555.1", new byte[200 * 1024], false));
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddDays(1));
        var pkcs8 = key.ExportPkcs8PrivateKey(); WebsiteCertificateMaterial material;
        try { material = WebsiteCertificateMaterial.ImportPkcs8(certificate.ExportCertificatePem(), pkcs8); }
        finally { CryptographicOperations.ZeroMemory(pkcs8); }
        using var fixture = new Fixture(material); var calls = 0;
        Assert.InRange(material.ExportCertificateChainPem().Length, 256 * 1024 + 1, WebsiteCertificateMaterial.MaximumChainPemCharacters);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => fixture.Stage(_ => ++calls == 2 ? throw new UnauthorizedAccessException() : Task.CompletedTask));
        Assert.Empty(Directory.EnumerateFiles(fixture.Root, "privkey.pem", SearchOption.AllDirectories));
        Assert.Empty(Directory.EnumerateDirectories(fixture.Root, "*.tmp", SearchOption.AllDirectories));
    }
    [Fact]
    public async Task ImmutableRevisionIsPrivateReplaysWithoutRewriteAndNeverChangesActiveConfiguration()
    {
        using var fixture = new Fixture();
        var active = Path.Combine(fixture.Root, "current.conf"); File.WriteAllText(active, "synthetic-active-http");
        var first = await fixture.Stage(); var stamp = File.GetLastWriteTimeUtc(fixture.KeyPath);
        var second = await fixture.Stage();
        Assert.Equal("Stored", first.State); Assert.Equal("Present", second.State);
        Assert.Equal(stamp, File.GetLastWriteTimeUtc(fixture.KeyPath));
        Assert.Equal("synthetic-active-http", File.ReadAllText(active));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(fixture.KeyPath));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(Path.GetDirectoryName(fixture.KeyPath)!));
        Assert.False(File.Exists(Path.Combine(fixture.Root, "pending.json")));
        Assert.Equal(fixture.Binding.OperationId, first.OperationId);
    }

    [Fact]
    public async Task LateRevocationAndCancellationRemoveTemporaryKeyFiles()
    {
        using var fixture = new Fixture(); var calls = 0;
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => fixture.Stage(_ => ++calls == 2 ? throw new UnauthorizedAccessException() : Task.CompletedTask));
        Assert.Equal(2, calls); Assert.Empty(Directory.EnumerateFiles(fixture.Root, "privkey.pem", SearchOption.AllDirectories));
        Assert.Empty(Directory.EnumerateDirectories(fixture.Root, "*.tmp", SearchOption.AllDirectories));
        using var cancel = new CancellationTokenSource(); calls = 0;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => fixture.Stage(_ =>
        { if (++calls == 2) cancel.Cancel(); return Task.CompletedTask; }, cancel.Token));
        Assert.Empty(Directory.EnumerateFiles(fixture.Root, "privkey.pem", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task ExpiryDuringInstallationCannotLeaveACompleteRevision()
    {
        using var fixture = new Fixture(); var calls = 0;
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Stage(_ =>
        { if (++calls == 2) fixture.Clock.Now = fixture.Binding.ExpiresAtUtc; return Task.CompletedTask; }));
        Assert.False(Directory.Exists(Path.GetDirectoryName(fixture.KeyPath)));
        Assert.Empty(Directory.EnumerateFiles(fixture.Root, "privkey.pem", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task WrongRuntimePlanAndActorAreRejectedBeforeAnyKeyFilesAreSaved()
    {
        using var fixture = new Fixture();
        foreach (var wrong in new[] { fixture.Binding with { InstanceId = new('b', 64) }, fixture.Binding with { HostResourceId = "other-host" },
                     fixture.Binding with { ContentRootId = "other-content" }, fixture.Binding with { TopologySha256 = new('b', 64) },
                     fixture.Binding with { TargetGeneration = new('b', 64) }, fixture.Binding with { Owner = "peer" },
                     fixture.Binding with { CertificateVersion = 2 } })
            await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Store.StageAsync(wrong, fixture.Envelope, fixture.Plan,
                fixture.Cipher, fixture.Clock, Allow, default));
        Assert.Empty(Directory.EnumerateFiles(fixture.Root, "privkey.pem", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task WrongHostnameAndPendingPublicationRefuseInstallation()
    {
        using var fixture = new Fixture();
        var plain = StaticSiteRuntimePlan.Create(StaticSiteConfiguration.Create([new(fixture.Site,
            fixture.Plan.HostConfiguration.Sites.Single().Listeners, ["other.test"])], []));
        var wrong = plain.WithTlsReferences(fixture.Plan.TlsReferences!);
        var binding = fixture.Binding with { TargetGeneration = wrong.Generation };
        var envelope = fixture.Cipher.Seal(binding, fixture.Material, fixture.Clock);
        await Assert.ThrowsAsync<WebsiteCertificateException>(() => fixture.Store.StageAsync(binding, envelope, wrong, fixture.Cipher, fixture.Clock, Allow, default));
        File.WriteAllText(Path.Combine(fixture.Root, "pending.json"), "{}");
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Stage());
        Assert.Empty(Directory.EnumerateFiles(fixture.Root, "privkey.pem", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task CorruptPermissiveAndSymlinkedRevisionsAreNeverRepairedByReplay()
    {
        using var fixture = new Fixture(); await fixture.Stage();
        var saved = File.ReadAllBytes(fixture.KeyPath);
        File.WriteAllBytes(fixture.KeyPath, [1, 2, 3]);
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Stage());
        Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(fixture.KeyPath));
        File.WriteAllBytes(fixture.KeyPath, saved); System.Security.Cryptography.CryptographicOperations.ZeroMemory(saved);
        File.SetUnixFileMode(fixture.KeyPath, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead);
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Stage());
        Assert.True(File.GetUnixFileMode(fixture.KeyPath).HasFlag(UnixFileMode.GroupRead));
        File.Delete(fixture.KeyPath); File.CreateSymbolicLink(fixture.KeyPath, "missing-private-key");
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Stage());
        Assert.Equal("missing-private-key", new FileInfo(fixture.KeyPath).LinkTarget);
    }

    [Fact]
    public async Task ConcurrentInstallationsPublishOneCompleteRevision()
    {
        using var fixture = new Fixture();
        var results = await Task.WhenAll(fixture.Stage(), fixture.Stage());
        Assert.Equal(ConcurrentStates, results.Select(result => result.State).Order(StringComparer.Ordinal));
        Assert.Single(Directory.EnumerateFiles(fixture.Root, "privkey.pem", SearchOption.AllDirectories));
        Assert.Empty(Directory.EnumerateDirectories(fixture.Root, "*.tmp", SearchOption.AllDirectories));
    }

    private static Task Allow(CancellationToken token) { token.ThrowIfCancellationRequested(); return Task.CompletedTask; }
    private static string SourceDirectory([CallerFilePath] string path = "") => Path.GetDirectoryName(path)!;

    private sealed class Fixture : IDisposable
    {
        internal string Root { get; } = Path.Combine(SourceDirectory(), "tls-store." + Guid.NewGuid().ToString("N"));
        internal Guid Site { get; } = Guid.NewGuid();
        internal WebsiteCertificateMaterial Material { get; }
        internal WebsiteCertificateDeliveryCipher Cipher { get; } = new(new byte[32]);
        internal Clock Clock { get; } = new();
        internal StaticSiteRuntimePlan Plan { get; }
        internal WebsiteCertificateDeliveryBinding Binding { get; }
        internal WebsiteCertificateDeliveryEnvelope Envelope { get; }
        internal SiteTlsCertificateStore Store { get; }
        internal string KeyPath => Path.Combine(Root, WebsiteDraftTls.RevisionDirectory(Binding.CertificateId,
            Binding.CertificateVersion, Binding.PublicSha256)["/runtime/".Length..], "privkey.pem");
        internal Fixture(WebsiteCertificateMaterial? material = null)
        {
            Material = material ?? WebsiteCertificateMaterial.CreateSelfSigned(["delivery.test"], WebsiteCertificateKeyAlgorithm.EcdsaP256, 1, TimeProvider.System);
            Directory.CreateDirectory(Root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            var runtime = StaticSiteRuntimePlan.Create(StaticSiteConfiguration.Create([new(Site, [new("127.0.0.1", 18443)], ["delivery.test"])], []));
            var config = StaticSiteTlsConfiguration.Create(runtime, [new(Site, runtime.HostConfiguration.Sites.Single().Listeners, Guid.NewGuid(), 1, Material)], Clock.Now);
            var certificate = config.Bindings.Single().Certificate;
            Plan = runtime.WithTlsReferences([new(Site, new(certificate.Id, 1, certificate.PublicSha256, config.Bindings.Single().Listeners))]);
            Binding = new("owner", new('A', 64), Guid.NewGuid(), new('a', 64), new('a', 64), "site-host", "site-content", new('a', 64),
                runtime.TopologySha256, Plan.Generation, certificate.Id, 1, certificate.PublicSha256, Clock.Now, Clock.Now.AddMinutes(5));
            Envelope = Cipher.Seal(Binding, Material, Clock); Store = new(Root, Binding.HostResourceId, Binding.ContentRootId, Binding.InstanceId);
        }
        internal Task<SiteTlsCertificateReceipt> Stage(Func<CancellationToken, Task>? authorize = null, CancellationToken token = default) =>
            Store.StageAsync(Binding, Envelope, Plan, Cipher, Clock, authorize ?? Allow, token);
        public void Dispose() { Cipher.Dispose(); Material.Dispose(); Directory.Delete(Root, recursive: true); }
    }

    private sealed class Clock : TimeProvider
    {
        internal DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
