using System.Text.Json;
using WhaleDeck.Application.Abstractions;
using WhaleDeck.Application.Models;
using WhaleDeck.Application.Services;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using WhaleDeck.Application.Sites;

internal static class PathProbe
{
    internal static async Task RunAsync(string directory)
    {
        var now = DateTimeOffset.UtcNow;
        using var rootKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var middleKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var leafKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var root = Request("root", rootKey, true).CreateSelfSigned(now.AddDays(-5), now.AddDays(30));
        using var middlePublic = Request("middle", middleKey, true).Create(root, now.AddDays(-4), now.AddDays(20), new byte[] { 2 });
        using var middle = middlePublic.CopyWithPrivateKey(middleKey);
        using var leaf = Request("leaf", leafKey, false).Create(middle, now.AddDays(-3), now.AddDays(10), new byte[] { 3 });
        var rootFile = Path.Combine(directory, "isolated-root.pem");
        await File.WriteAllTextAsync(rootFile, root.ExportCertificatePem());

        var pem = leaf.ExportCertificatePem() + "\n" + middle.ExportCertificatePem();
        foreach (var variant in new[] { "clean", "leaf", "middle", "missing", "mixed", "denied" })
        {
            var fixture = new Lists(List(middle, leaf, variant == "leaf"), List(root, middle, variant is "middle" or "mixed"),
                variant is "missing" or "mixed");
            var clock = TimeProvider.System;
            var check = new WebsiteCrlPathCheck(new(clock), new(clock), fixture, clock);
            var checks = 0;
            try
            {
                var report = await check.CheckAsync(pem, _ =>
                {
                    if (++checks == 3 && variant == "denied") throw new UnauthorizedAccessException();
                    return Task.CompletedTask;
                }, default);
                var expected = variant switch { "clean" => "NotListed", "missing" => "Unknown", _ => "Revoked" };
                if (!report.Local.SystemChainTrusted || report.Status != expected || report.Entries.Count != 2 ||
                    fixture.Calls != 2 || checks != 4 || variant == "denied") throw new InvalidOperationException("CRL_PATH_" + variant + System.Text.Json.JsonSerializer.Serialize(report));
            }
            catch (UnauthorizedAccessException) when (variant == "denied" && fixture.Calls == 1) { }
        }

        var actor = new TerminalActor("owner", null, [], BffSessionValidation.Binding(new string('c', 64)), "crl-inspection", null);
        var json = JsonSerializer.Serialize(new { Sha256 = leaf.GetCertHashString(HashAlgorithmName.SHA256).ToLowerInvariant() });
        var material = new WebsiteCertificatePublicMaterial(actor.Subject, Guid.NewGuid(), 1, pem, json,
            WebsiteCertificateManagement.Digest(pem + "\n" + json));
        foreach (var variant in new[] { "clean", "leaf", "middle", "missing", "mixed" })
        {
            var store = new Observation(material);
            var time = TimeProvider.System;
            var service = new WebsiteCertificateInspection(new(store, store, time), store, new(time));
            var source = new Lists(List(middle, leaf, variant == "leaf"), List(root, middle, variant is "middle" or "mixed"),
                variant is "missing" or "mixed");
            var result = await service.CheckOnlineAsync(actor, material.Id, 1, new(new(time), new(time), source, time), store, default);
            var revoked = variant is "leaf" or "middle" or "mixed";
            if ((result.Report.Status == "Revoked") != revoked || store.Writes != (revoked ? 1 : 0))
                throw new InvalidOperationException("CRL_RECORD_" + variant);
        }

        byte[] List(X509Certificate2 issuer, X509Certificate2 target, bool revoke)
        {
            var builder = new CertificateRevocationListBuilder();
            if (revoke) builder.AddEntry(target, now.AddHours(-2));
            return builder.Build(issuer, 1, now.AddHours(2), HashAlgorithmName.SHA256, thisUpdate: now.AddHours(-1));
        }
    }

    private static CertificateRequest Request(string name, ECDsa key, bool ca)
    {
        var request = new CertificateRequest("CN=" + name + ".test", key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(ca, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(ca ? X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign : X509KeyUsageFlags.DigitalSignature, true));
        request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, false));
        var san = new SubjectAlternativeNameBuilder();
        san.AddDnsName(name + ".test");
        request.CertificateExtensions.Add(san.Build());
        request.CertificateExtensions.Add(CertificateRevocationListBuilder.BuildCrlDistributionPointExtension(["https://issuer.example/" + name], false));
        return request;
    }

    private sealed class Observation(WebsiteCertificatePublicMaterial expected) : IWebsiteCertificatePublicReader,
        IWebsiteCertificateRevocationStore, IPrivilegedIdentityDirectory, ILoginSessionRegistry
    {
        public int Writes { get; private set; }
        public Task<CurrentUserDto> ResolveForPrivilegedActionAsync(string subject, string? name, CancellationToken token) =>
            Task.FromResult(new CurrentUserDto(subject, name, [], true, DateTimeOffset.UtcNow.AddHours(1)));
        public Task<bool> IsActiveAsync(string subject, string loginBinding, CancellationToken token) => Task.FromResult(true);
        public Task<WebsiteCertificatePublicMaterial?> ReadAsync(string owner, Guid id, CancellationToken token) =>
            Task.FromResult<WebsiteCertificatePublicMaterial?>(owner == expected.Owner && id == expected.Id ? expected : null);
        public async Task RecordAsync(TerminalActor actor, WebsiteCertificatePublicMaterial material,
            Func<CancellationToken, Task> authorize, CancellationToken token)
        {
            await authorize(token);
            if (actor.Subject != expected.Owner || material != expected) throw new InvalidOperationException("CRL_RECORD_CHANGED");
            Writes++;
        }
    }

    private sealed class Lists(byte[] leaf, byte[] middle, bool missing) : IWebsiteCertificateCrlSource
    {
        internal int Calls { get; private set; }
        public Task<byte[]> FetchAsync(Uri address, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (address.AbsolutePath != (++Calls == 1 ? "/leaf" : "/middle")) throw new InvalidOperationException();
            if (missing && Calls == 1) throw new WebsiteCertificateCrlSourceException("UNAVAILABLE");
            return Task.FromResult(Calls == 1 ? leaf : middle);
        }
    }
}
