using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using WhaleDeck.Application.Sites;

namespace WhaleDeck.Agent.Sites;

internal sealed partial class SitePublicationFiles
{
    internal X509Certificate2 ReadTlsPeer(SiteRuntimeTlsProbe probe, string hostname, TimeProvider clock)
    {
        var relative = WebsiteDraftTls.RevisionDirectory(probe.CertificateId, probe.CertificateVersion, probe.PublicSha256)["/runtime/".Length..];
        CheckDirectoryChain(Resolve(relative));
        var entry = Stat(Resolve(relative));
        if (entry.Uid != GetUid() || (entry.Mode & 511) != 448) throw Invalid();
        var chain = Read(relative + "/fullchain.pem", WebsiteCertificateMaterial.MaximumChainPemCharacters);
        var key = ReadBytes(relative + "/privkey.pem", WebsiteCertificateMaterial.MaximumKeyPemCharacters);
        char[]? characters = null; byte[]? pkcs8 = null;
        try
        {
            characters = Encoding.ASCII.GetChars(key);
            if (!PemEncoding.TryFind(characters, out var fields) || !characters.AsSpan()[fields.Label].SequenceEqual("PRIVATE KEY") ||
                fields.DecodedDataLength is < 1 or > WebsiteCertificateMaterial.MaximumKeyPemCharacters ||
                !characters.AsSpan()[..fields.Location.Start.GetOffset(characters.Length)].Trim().IsEmpty ||
                !characters.AsSpan()[fields.Location.End.GetOffset(characters.Length)..].Trim().IsEmpty)
                throw Invalid();
            pkcs8 = new byte[fields.DecodedDataLength];
            if (!Convert.TryFromBase64Chars(characters.AsSpan()[fields.Base64Data], pkcs8, out var written) || written != pkcs8.Length) throw Invalid();
            using var material = WebsiteCertificateMaterial.ImportPkcs8(chain, pkcs8);
            if (WebsiteDraftWrite.Hash(material.ExportCertificateChainPem() + "\n" + JsonSerializer.Serialize(material.Information)) != probe.PublicSha256)
                throw Invalid();
            material.CheckHostnameAndTime(SiteTlsHealthProbe.PeerName(hostname), clock.GetUtcNow());
            using var certificate = material.CreateTlsCertificate();
            return X509CertificateLoader.LoadCertificate(certificate.RawData);
        }
        catch (Exception error) when (error is CryptographicException or ArgumentException or WebsiteCertificateException)
        { throw new InvalidOperationException("SITE_RUNTIME_TLS_CERTIFICATE_INVALID"); }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            if (characters is not null) CryptographicOperations.ZeroMemory(MemoryMarshal.AsBytes(characters.AsSpan()));
            if (pkcs8 is not null) CryptographicOperations.ZeroMemory(pkcs8);
        }
    }
}
