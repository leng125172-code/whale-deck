using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using WhaleDeck.Application.Sites;

namespace WhaleDeck.Agent.Sites;

public sealed record SiteTlsCertificateReceipt(Guid OperationId, string InstanceId, string TargetGeneration,
    Guid CertificateId, long CertificateVersion, string PublicSha256, string State);

/// <summary>Private Agent certificate cache. Its caller must check live actor/session and runtime identity before installation.</summary>
[SupportedOSPlatform("linux")]
public sealed class SiteTlsCertificateStore
{
    private readonly SitePublicationFiles files;
    private readonly string hostResourceId;
    private readonly string contentRootId;
    private readonly string instanceId;

    public SiteTlsCertificateStore(string registeredRoot, string hostResourceId, string contentRootId, string instanceId)
    {
        files = new(registeredRoot);
        this.hostResourceId = hostResourceId; this.contentRootId = contentRootId; this.instanceId = instanceId;
    }

    public async Task<SiteTlsCertificateReceipt> StageAsync(WebsiteCertificateDeliveryBinding expected,
        WebsiteCertificateDeliveryEnvelope envelope, StaticSiteRuntimePlan plan, WebsiteCertificateDeliveryCipher cipher,
        TimeProvider clock, Func<CancellationToken, Task> authorize, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(expected); ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(cipher); ArgumentNullException.ThrowIfNull(authorize);
        expected.RequireCurrent(clock);
        if (expected.HostResourceId != hostResourceId || expected.ContentRootId != contentRootId || expected.InstanceId != instanceId ||
            expected.TargetGeneration != plan.Generation || expected.TopologySha256 != plan.TopologySha256 || plan.TlsReferences is null)
            throw WebsiteCertificateDeliveryBindingError();
        var references = plan.TlsReferences.Where(reference => reference.Selection.CertificateId == expected.CertificateId &&
            reference.Selection.CertificateVersion == expected.CertificateVersion && reference.Selection.PublicSha256 == expected.PublicSha256).ToArray();
        if (references.Length == 0) throw WebsiteCertificateDeliveryBindingError();
        await SitePublicationFiles.ProcessGate.WaitAsync(token);
        try
        {
            using var locked = files.Lock();
            if (files.Exists("pending.json")) throw new InvalidOperationException("SITE_PUBLICATION_UNRESOLVED");
            await authorize(token); token.ThrowIfCancellationRequested();
            using var material = cipher.Open(expected, envelope, clock);
            void CheckMaterial()
            {
                expected.RequireCurrent(clock);
                foreach (var reference in references)
                    foreach (var hostname in plan.HostConfiguration.Sites.Single(site => site.Id == reference.SiteId).Hostnames)
                        material.CheckHostnameAndTime(hostname.StartsWith('[') ? hostname[1..^1] : hostname, clock.GetUtcNow());
            }
            CheckMaterial();
            var pkcs8 = material.ExportPkcs8PrivateKey();
            var characters = new char[PemEncoding.GetEncodedSize("PRIVATE KEY".Length, pkcs8.Length)];
            byte[]? keyPem = null;
            try
            {
                if (!PemEncoding.TryWrite("PRIVATE KEY", pkcs8, characters, out var written)) throw WebsiteCertificateDeliveryBindingError();
                keyPem = new byte[Encoding.ASCII.GetByteCount(characters.AsSpan(0, written))];
                _ = Encoding.ASCII.GetBytes(characters.AsSpan(0, written), keyPem);
                var chain = Encoding.UTF8.GetBytes(material.ExportCertificateChainPem());
                var installed = await files.InstallTlsRevisionAsync(expected, chain, keyPem, async ct =>
                {
                    await authorize(ct); ct.ThrowIfCancellationRequested(); CheckMaterial();
                    if (files.Exists("pending.json")) throw new InvalidOperationException("SITE_PUBLICATION_UNRESOLVED");
                }, token);
                return new(expected.OperationId, instanceId, expected.TargetGeneration, expected.CertificateId,
                    expected.CertificateVersion, expected.PublicSha256, installed ? "Stored" : "Present");
            }
            finally
            {
                CryptographicOperations.ZeroMemory(pkcs8);
                CryptographicOperations.ZeroMemory(MemoryMarshal.AsBytes(characters.AsSpan()));
                if (keyPem is not null) CryptographicOperations.ZeroMemory(keyPem);
            }
        }
        finally { SitePublicationFiles.ProcessGate.Release(); }
    }

    private static InvalidOperationException WebsiteCertificateDeliveryBindingError() => new("WEBSITE_CERTIFICATE_DELIVERY_INVALID");
}
