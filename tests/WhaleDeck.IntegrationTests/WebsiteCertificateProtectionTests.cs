using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using WhaleDeck.Application.Sites;
using WhaleDeck.Infrastructure.Agent;

namespace WhaleDeck.IntegrationTests;

public sealed class WebsiteCertificateProtectionTests
{
    [Fact]
    public void RuntimeSealerUsesOnlyItsBoundedConfiguredCapabilityFileAndNeverRenewsTheBinding()
    {
        var directory = Directory.CreateTempSubdirectory("wd-delivery-sealer-");
        var secret = RandomNumberGenerator.GetBytes(32);
        try
        {
            var path = Path.Combine(directory.FullName, "capability.key");
            var protector = new WebsiteCertificateKeyProtector(new EphemeralDataProtectionProvider());
            var sealer = new WebsiteCertificateRuntimeSealer(protector, new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> { ["Agent:CapabilityKeyFile"] = path }).Build());
            using var material = WebsiteCertificateMaterial.CreateSelfSigned(["sealer.test"], WebsiteCertificateKeyAlgorithm.EcdsaP256, 1, TimeProvider.System);
            var id = Guid.NewGuid(); var now = DateTimeOffset.UtcNow;
            var publicSha = WebsiteCertificateManagement.Digest(material.ExportCertificateChainPem() + "\n" + System.Text.Json.JsonSerializer.Serialize(material.Information));
            var binding = new WebsiteCertificateDeliveryBinding("owner", new('A', 64), Guid.NewGuid(), new('a', 64), new('a', 64),
                "site-host", "sites", new('a', 64), new('a', 64), new('a', 64), id, 1, publicSha, now, now.AddMinutes(5));
            var key = material.ExportPkcs8PrivateKey(); byte[] stored;
            try { stored = protector.Protect(new(binding.Owner, id, 1, publicSha), key); }
            finally { CryptographicOperations.ZeroMemory(key); }
            Assert.Equal("WEBSITE_CERTIFICATE_DELIVERY_UNAVAILABLE", Assert.Throws<InvalidOperationException>(() =>
                sealer.Seal(binding, material.ExportCertificateChainPem(), stored, TimeProvider.System)).Message);
            foreach (var size in new[] { 0, 31, 4097 })
            {
                File.WriteAllBytes(path, new byte[size]);
                Assert.Equal("WEBSITE_CERTIFICATE_DELIVERY_UNAVAILABLE", Assert.Throws<InvalidOperationException>(() =>
                    sealer.Seal(binding, material.ExportCertificateChainPem(), stored, TimeProvider.System)).Message);
            }
            File.WriteAllBytes(path, secret);
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            var envelope = sealer.Seal(binding, material.ExportCertificateChainPem(), stored, TimeProvider.System);
            Assert.Equal(binding, envelope.Binding);
            using var receiver = new WebsiteCertificateDeliveryCipher(secret);
            using var opened = receiver.Open(binding, envelope, TimeProvider.System);
            Assert.Equal(material.Information.Sha256, opened.Information.Sha256);
        }
        finally { CryptographicOperations.ZeroMemory(secret); directory.Delete(recursive: true); }
    }

    [Fact]
    public void ApiStoredKeyBecomesAnOperationBoundEnvelopeWithoutSharingItsProtectionProvider()
    {
        var provider = new TrackingProvider(new EphemeralDataProtectionProvider());
        var protector = new WebsiteCertificateKeyProtector(provider);
        using var material = WebsiteCertificateMaterial.CreateSelfSigned(["protection.test"], WebsiteCertificateKeyAlgorithm.EcdsaP256, 1, TimeProvider.System);
        var runtime = StaticSiteRuntimePlan.Create(StaticSiteConfiguration.Create([new(Guid.NewGuid(), [new("127.0.0.1", 18443)], ["protection.test"])], []));
        var config = StaticSiteTlsConfiguration.Create(runtime, [new(runtime.HostConfiguration.Sites.Single().Id,
            runtime.HostConfiguration.Sites.Single().Listeners, Guid.NewGuid(), 1, material)], DateTimeOffset.UtcNow);
        var revision = config.Bindings.Single().Certificate; var now = DateTimeOffset.UtcNow;
        var binding = new WebsiteCertificateDeliveryBinding("owner", new('A', 64), Guid.NewGuid(), new('a', 64), new('a', 64),
            "site-host", "site-content", new('a', 64), runtime.TopologySha256, config.Generation,
            revision.Id, revision.Version, revision.PublicSha256, now, now.AddMinutes(5));
        var key = material.ExportPkcs8PrivateKey(); byte[] stored;
        try { stored = protector.Protect(new(binding.Owner, revision.Id, 1, revision.PublicSha256), key); }
        finally { CryptographicOperations.ZeroMemory(key); }
        using var sender = new WebsiteCertificateDeliveryCipher(new byte[32]);
        var envelope = protector.SealForRuntime(binding, revision.ChainPem, stored, sender, TimeProvider.System);
        Assert.NotNull(provider.LastOpened); Assert.All(provider.LastOpened, value => Assert.Equal((byte)0, value));
        using var receiver = new WebsiteCertificateDeliveryCipher(new byte[32]);
        using var opened = receiver.Open(binding, envelope, TimeProvider.System);
        Assert.Equal(material.Information.Sha256, opened.Information.Sha256);
        Assert.Throws<InvalidOperationException>(() => protector.SealForRuntime(binding, "invalid public chain", stored, sender, TimeProvider.System));
        Assert.All(provider.LastOpened, value => Assert.Equal((byte)0, value));
        foreach (var wrong in new[] { binding with { Owner = "peer" }, binding with { CertificateVersion = 2 },
                     binding with { CertificateId = Guid.NewGuid() }, binding with { PublicSha256 = new('b', 64) } })
            Assert.Throws<InvalidOperationException>(() => protector.SealForRuntime(wrong, revision.ChainPem, stored, sender, TimeProvider.System));
        var peerProtector = new WebsiteCertificateKeyProtector(new EphemeralDataProtectionProvider());
        Assert.Throws<InvalidOperationException>(() => peerProtector.SealForRuntime(binding, revision.ChainPem, stored, sender, TimeProvider.System));
    }

    private sealed class TrackingProvider(IDataProtectionProvider inner) : IDataProtectionProvider
    {
        internal byte[]? LastOpened { get; set; }
        public IDataProtector CreateProtector(string purpose) => new TrackingProtector(inner.CreateProtector(purpose), this);
    }

    private sealed class TrackingProtector(IDataProtector inner, TrackingProvider owner) : IDataProtector
    {
        public IDataProtector CreateProtector(string purpose) => new TrackingProtector(inner.CreateProtector(purpose), owner);
        public byte[] Protect(byte[] plaintext) => inner.Protect(plaintext);
        public byte[] Unprotect(byte[] protectedData)
        { var bytes = inner.Unprotect(protectedData); owner.LastOpened = bytes; return bytes; }
    }

    [Fact]
    public void CiphertextCannotMoveBetweenOwnerCertificateVersionOrPublicInformation()
    {
        var provider = new EphemeralDataProtectionProvider();
        var protector = new WebsiteCertificateKeyProtector(provider);
        var binding = new WebsiteCertificateKeyBinding("owner", Guid.NewGuid(), 1, new string('a', 64));
        using var material = WebsiteCertificateMaterial.CreateSelfSigned(["protection.test"], WebsiteCertificateKeyAlgorithm.EcdsaP256, 1, TimeProvider.System);
        var key = material.ExportPkcs8PrivateKey(); byte[] cipher;
        try { cipher = protector.Protect(binding, key); Assert.False(cipher.AsSpan().SequenceEqual(key)); }
        finally { CryptographicOperations.ZeroMemory(key); }
        Assert.Equal("stored", protector.State(binding, cipher));
        foreach (var wrong in new[] { binding with { Owner = "peer" }, binding with { Id = Guid.NewGuid() },
                     binding with { Version = 2 }, binding with { PublicSha256 = new string('b', 64) } })
            Assert.Equal("unavailable", protector.State(wrong, cipher));
        cipher[^1] ^= 1;
        Assert.Equal("unavailable", protector.State(binding, cipher));
    }
}
