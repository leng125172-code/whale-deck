using System.Security.Cryptography.X509Certificates;
using System.Text.Json;

namespace WhaleDeck.Application.Sites;

public static class WebsitePublishedPeer
{
    // Only the public certificate chain is needed to identify a published endpoint.
    public static X509Certificate2 ReadLeaf(string chainPem, string publicSha256)
    {
        var parsed = new List<X509Certificate2>();
        try
        {
            foreach (var block in WebsiteCertificateMaterial.PublicCertificatePemBlocks(chainPem))
                parsed.Add(X509Certificate2.CreateFromPem(block));
            var information = WebsiteCertificateMaterial.InspectPublic(parsed[0], parsed.Skip(1).ToArray());
            var canonical = string.Join('\n', parsed.Select(c => c.ExportCertificatePem())) + "\n";
            if (chainPem != canonical || WebsiteDraftWrite.Hash(canonical + "\n" + JsonSerializer.Serialize(information)) != publicSha256)
                throw new InvalidOperationException("SITE_RUNTIME_TLS_PEER_UNCONFIRMED");
            return X509CertificateLoader.LoadCertificate(parsed[0].RawData);
        }
        finally { foreach (var certificate in parsed) certificate.Dispose(); }
    }
}
