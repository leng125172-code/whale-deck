using System.Security.Cryptography;
using WhaleDeck.Application.Sites;

namespace WhaleDeck.Agent.Sites;

internal sealed partial class SitePublicationFiles
{
    internal async Task<bool> InstallTlsRevisionAsync(WebsiteCertificateDeliveryBinding binding, byte[] chain, byte[] keyPem,
        Func<CancellationToken, Task> beforeInstall, CancellationToken token)
    {
        var relative = WebsiteDraftTls.RevisionDirectory(binding.CertificateId, binding.CertificateVersion, binding.PublicSha256)["/runtime/".Length..];
        if (Directory.Exists(Resolve(relative)))
        {
            RequireTlsBytes(relative, chain, keyPem);
            await beforeInstall(token);
            RequireTlsBytes(relative, chain, keyPem);
            return false;
        }
        EnsureDirectory("tls");
        var owner = "tls/" + binding.CertificateId.ToString("N");
        if (!Directory.Exists(Resolve(owner)) && Directory.EnumerateFileSystemEntries(Resolve("tls")).Take(512).Count() >= 512)
            throw new InvalidOperationException("SITE_TLS_RETENTION_REQUIRED");
        EnsureDirectory(owner);
        if (Directory.EnumerateFileSystemEntries(Resolve(owner)).Take(64).Count() >= 64)
            throw new InvalidOperationException("SITE_TLS_RETENTION_REQUIRED");
        var temporary = relative + "." + Guid.NewGuid().ToString("N") + ".tmp";
        EnsureDirectory(temporary);
        try
        {
            WriteBytes(temporary + "/fullchain.pem", chain);
            WriteBytes(temporary + "/privkey.pem", keyPem);
            await beforeInstall(token);
            RequireTlsBytes(temporary, chain, keyPem);
            token.ThrowIfCancellationRequested();
            Directory.Move(Resolve(temporary), Resolve(relative));
            SyncDirectory(Resolve(owner));
            return true;
        }
        finally
        {
            if (Directory.Exists(Resolve(temporary)))
            {
                foreach (var file in new[] { "fullchain.pem", "privkey.pem" })
                    if (Exists(temporary + "/" + file)) Remove(temporary + "/" + file,
                        file == "fullchain.pem" ? WebsiteCertificateMaterial.MaximumChainPemCharacters : WebsiteCertificateMaterial.MaximumKeyPemCharacters);
                Directory.Delete(Resolve(temporary));
                SyncDirectory(Resolve(owner));
            }
        }
    }

    private void RequireTlsBytes(string relative, byte[] chain, byte[] keyPem)
    {
        CheckDirectoryChain(Resolve(relative));
        var entry = Stat(Resolve(relative));
        if (entry.Uid != GetUid() || (entry.Mode & 511) != 448) throw Invalid();
        var storedChain = ReadBytes(relative + "/fullchain.pem", WebsiteCertificateMaterial.MaximumChainPemCharacters);
        var storedKey = ReadBytes(relative + "/privkey.pem", WebsiteCertificateMaterial.MaximumKeyPemCharacters);
        try
        {
            if (!storedChain.AsSpan().SequenceEqual(chain) || !CryptographicOperations.FixedTimeEquals(storedKey, keyPem))
                throw new InvalidOperationException("SITE_TLS_REVISION_CHANGED");
        }
        finally { CryptographicOperations.ZeroMemory(storedKey); }
    }
}
