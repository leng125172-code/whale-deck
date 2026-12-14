using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using WhaleDeck.Application.Sites;
using WhaleDeck.Infrastructure.Agent;

namespace WhaleDeck.IntegrationTests;

public sealed class WebsiteCertificateProtectionTests
{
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
