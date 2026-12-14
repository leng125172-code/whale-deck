using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using WhaleDeck.Application.Sites;
using WhaleDeck.Infrastructure.Agent;

namespace WhaleDeck.IntegrationTests;

public sealed class WebsiteCertificateProtectionTests
{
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
