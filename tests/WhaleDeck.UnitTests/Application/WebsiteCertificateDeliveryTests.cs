using System.Security.Cryptography;
using System.Text.Json;
using WhaleDeck.Application.Sites;

namespace WhaleDeck.UnitTests.Application;

public sealed class WebsiteCertificateDeliveryTests
{
    [Theory]
    [InlineData(WebsiteCertificateKeyAlgorithm.EcdsaP256)]
    [InlineData(WebsiteCertificateKeyAlgorithm.EcdsaP384)]
    [InlineData(WebsiteCertificateKeyAlgorithm.Rsa2048)]
    [InlineData(WebsiteCertificateKeyAlgorithm.Rsa3072)]
    public void EncryptedRoundtripKeepsMaterialAndDoesNotSerializePrivateKey(WebsiteCertificateKeyAlgorithm algorithm)
    {
        using var material = WebsiteCertificateMaterial.CreateSelfSigned(["delivery.test"], algorithm, 1, TimeProvider.System);
        var binding = Binding(material); using var sender = new WebsiteCertificateDeliveryCipher(new byte[32]);
        using var receiver = new WebsiteCertificateDeliveryCipher(new byte[32]);
        var envelope = sender.Seal(binding, material, TimeProvider.System);
        using var opened = receiver.Open(binding, envelope, TimeProvider.System);
        Assert.Equal(material.Information.Sha256, opened.Information.Sha256);
        Assert.False(opened.Information.TrustValidated);
        var key = material.ExportPkcs8PrivateKey();
        try
        {
            var json = JsonSerializer.Serialize(envelope);
            Assert.DoesNotContain(Convert.ToBase64String(key), json, StringComparison.Ordinal);
            Assert.DoesNotContain("PRIVATE KEY", json, StringComparison.Ordinal);
        }
        finally { CryptographicOperations.ZeroMemory(key); }
        Assert.Equal("Website certificate delivery [private material redacted]", envelope.ToString());
        Assert.DoesNotContain(binding.LoginBinding, binding.ToString(), StringComparison.Ordinal);
        Assert.NotEqual(envelope.Ciphertext, sender.Seal(binding, material, TimeProvider.System).Ciphertext);
    }

    [Fact]
    public void EveryContextFieldIsAuthenticatedEvenWhenEnvelopeAndExpectedAreBothRewritten()
    {
        using var material = Material(); var binding = Binding(material);
        using var cipher = new WebsiteCertificateDeliveryCipher(new byte[32]);
        var envelope = cipher.Seal(binding, material, TimeProvider.System);
        var changed = new[] { binding with { Owner = "peer" }, binding with { LoginBinding = new('B', 64) },
            binding with { OperationId = Guid.NewGuid() }, binding with { RequestSha256 = new('b', 64) },
            binding with { PlanSha256 = new('b', 64) }, binding with { HostResourceId = "other-host" },
            binding with { ContentRootId = "other-content" }, binding with { InstanceId = new('b', 64) },
            binding with { TopologySha256 = new('b', 64) }, binding with { TargetGeneration = new('b', 64) },
            binding with { CertificateId = Guid.NewGuid() }, binding with { CertificateVersion = 2 },
            binding with { PublicSha256 = new('b', 64) }, binding with { IssuedAtUtc = binding.IssuedAtUtc.AddTicks(-1) },
            binding with { ExpiresAtUtc = binding.ExpiresAtUtc.AddTicks(-1) } };
        foreach (var wrong in changed)
        {
            AssertInvalid(() => cipher.Open(wrong, envelope, TimeProvider.System));
            AssertInvalid(() => cipher.Open(wrong, envelope with { Binding = wrong }, TimeProvider.System));
        }
    }

    [Fact]
    public void WrongSecretChainAndCiphertextCannotBeOpened()
    {
        using var material = Material(); var binding = Binding(material);
        using var cipher = new WebsiteCertificateDeliveryCipher(new byte[32]);
        using var peer = new WebsiteCertificateDeliveryCipher(Enumerable.Repeat((byte)1, 32).ToArray());
        var envelope = cipher.Seal(binding, material, TimeProvider.System);
        AssertInvalid(() => peer.Open(binding, envelope, TimeProvider.System));
        using var other = Material();
        AssertInvalid(() => cipher.Open(binding, envelope with { CertificateChainPem = other.ExportCertificateChainPem() }, TimeProvider.System));
        var bytes = Convert.FromBase64String(envelope.Ciphertext); bytes[^1] ^= 1;
        AssertInvalid(() => cipher.Open(binding, envelope with { Ciphertext = Convert.ToBase64String(bytes) }, TimeProvider.System));
        foreach (var invalid in new[] { "bad", new string('A', 22001), Convert.ToBase64String(new byte[30]) })
            AssertInvalid(() => cipher.Open(binding, envelope with { Ciphertext = invalid }, TimeProvider.System));
    }

    [Fact]
    public void LifetimeAndShapeAreBoundedAndDisposedCipherCannotBeReused()
    {
        using var material = Material(); var binding = Binding(material); var clock = new FixedClock(binding.IssuedAtUtc);
        using var cipher = new WebsiteCertificateDeliveryCipher(new byte[32]);
        var envelope = cipher.Seal(binding, material, clock);
        AssertInvalid(() => cipher.Open(binding, envelope, new FixedClock(binding.IssuedAtUtc.AddTicks(-1))));
        AssertInvalid(() => cipher.Open(binding, envelope, new FixedClock(binding.ExpiresAtUtc)));
        foreach (var invalid in new[] { binding with { ExpiresAtUtc = binding.IssuedAtUtc.AddMinutes(5).AddTicks(1) },
                     binding with { Owner = "\n" }, binding with { CertificateVersion = 0 }, binding with { HostResourceId = "../host" } })
            AssertInvalid(() => cipher.Seal(invalid, material, clock));
        cipher.Dispose();
        Assert.Throws<ObjectDisposedException>(() => cipher.Open(binding, envelope, clock));
        Assert.Throws<InvalidOperationException>(() => new WebsiteCertificateDeliveryCipher(new byte[31]));
    }

    [Fact]
    public void Pkcs8ImportRejectsTrailingBytesAndMismatchedKeys()
    {
        using var material = Material(); using var other = Material(); var key = material.ExportPkcs8PrivateKey();
        try
        {
            Assert.Throws<WebsiteCertificateException>(() => WebsiteCertificateMaterial.ImportPkcs8(other.ExportCertificateChainPem(), key));
            var trailing = key.Concat(new byte[] { 0 }).ToArray();
            try { Assert.Throws<WebsiteCertificateException>(() => WebsiteCertificateMaterial.ImportPkcs8(material.ExportCertificateChainPem(), trailing)); }
            finally { CryptographicOperations.ZeroMemory(trailing); }
        }
        finally { CryptographicOperations.ZeroMemory(key); }
    }

    internal static WebsiteCertificateMaterial Material() => WebsiteCertificateMaterial.CreateSelfSigned(["delivery.test"],
        WebsiteCertificateKeyAlgorithm.EcdsaP256, 1, TimeProvider.System);

    internal static WebsiteCertificateDeliveryBinding Binding(WebsiteCertificateMaterial material)
    {
        var id = Guid.NewGuid(); var now = DateTimeOffset.UtcNow.AddSeconds(-1);
        var runtime = StaticSiteRuntimePlan.Create(StaticSiteConfiguration.Create([new(Guid.NewGuid(), [new("127.0.0.1", 18443)], ["delivery.test"])], []));
        var plan = StaticSiteTlsConfiguration.Create(runtime, [new(runtime.HostConfiguration.Sites.Single().Id,
            runtime.HostConfiguration.Sites.Single().Listeners, id, 1, material)], now);
        return new("owner", new('A', 64), Guid.NewGuid(), new('a', 64), new('a', 64), "site-host", "site-content", new('a', 64),
            runtime.TopologySha256, plan.Generation, id, 1, plan.Bindings.Single().Certificate.PublicSha256, now, now.AddMinutes(4));
    }

    private static void AssertInvalid(Action action) => Assert.Equal("WEBSITE_CERTIFICATE_DELIVERY_INVALID", Assert.Throws<InvalidOperationException>(action).Message);
    private sealed class FixedClock(DateTimeOffset now) : TimeProvider { public override DateTimeOffset GetUtcNow() => now; }
}
