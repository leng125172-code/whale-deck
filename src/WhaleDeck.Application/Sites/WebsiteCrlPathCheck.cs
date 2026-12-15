using System.Formats.Asn1;
using System.Security.Cryptography.X509Certificates;

namespace WhaleDeck.Application.Sites;

public sealed record WebsiteCrlPathEntry(string CertificateSha256, WebsiteCertificateCrlResult Result);
public sealed record WebsiteCrlPathReport(WebsiteCertificateChainReport Local, string Status,
    IReadOnlyList<WebsiteCrlPathEntry> Entries);

public sealed class WebsiteCrlPathCheck(WebsiteCertificateChainCheck chain, WebsiteCertificateCrlCheck verifier,
    IWebsiteCertificateCrlSource source, TimeProvider clock)
{
    public async Task<WebsiteCrlPathReport> CheckAsync(string pem, Func<CancellationToken, Task> authorize, CancellationToken token)
    {
        await authorize(token);
        var local = chain.BuildPath(pem, out var path, token);
        if (local.RevocationStatus == "Revoked") return new(local, "Revoked", []);
        if (!local.SystemChainTrusted || path.Length is < 2 or > WebsiteCertificateMaterial.MaximumCertificates)
            return new(local, "Unknown", []);

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(20));
        var entries = new List<WebsiteCrlPathEntry>();
        for (var index = 0; index < path.Length - 1; index++)
        {
            token.ThrowIfCancellationRequested();
            using var current = X509CertificateLoader.LoadCertificate(path[index]);
            using var issuer = X509CertificateLoader.LoadCertificate(path[index + 1]);
            WebsiteCertificateCrlResult result;
            var uri = DistributionPoint(current);
            if (uri is null) result = new("Unknown", "CRL_DISTRIBUTION_UNSUPPORTED");
            else if (deadline.IsCancellationRequested) result = new("Unknown", "CRL_SOURCE_TIMEOUT");
            else
            {
                await authorize(token);
                try
                {
                    var bytes = await source.FetchAsync(uri, deadline.Token);
                    result = verifier.Check(bytes, current, issuer, deadline.Token);
                }
                catch (WebsiteCertificateCrlSourceException) { result = new("Unknown", "CRL_SOURCE_UNAVAILABLE"); }
                catch (OperationCanceledException) when (!token.IsCancellationRequested && deadline.IsCancellationRequested)
                { result = new("Unknown", "CRL_SOURCE_TIMEOUT"); }
            }
            entries.Add(new(local.BuiltChainSha256[index], result));
        }
        await authorize(token);
        token.ThrowIfCancellationRequested();
        var now = clock.GetUtcNow();
        var status = entries.Any(item => item.Result.Status == "Revoked") ? "Revoked" :
            entries.All(item => item.Result.Status == "NotListed" && item.Result.NextUpdateUtc > now && item.Result.ThisUpdateUtc <= now)
                ? "NotListed" : "Unknown";
        return new(local, status, entries.AsReadOnly());
    }

    // Accept full-name URI distribution points only. Reasons or cRLIssuer require separate scope handling.
    private static Uri? DistributionPoint(X509Certificate2 certificate)
    {
        var extension = certificate.Extensions["2.5.29.31"];
        if (extension is null || extension.RawData.Length > 16384 || certificate.Extensions["2.5.29.46"] is not null) return null;
        try
        {
            var reader = new AsnReader(extension.RawData, AsnEncodingRules.DER);
            var points = reader.ReadSequence();
            reader.ThrowIfNotEmpty();
            var tag = new Asn1Tag(TagClass.ContextSpecific, 0, true);
            Uri? selected = null;
            var count = 0;
            while (points.HasData)
            {
                var point = points.ReadSequence();
                var name = point.ReadSequence(tag);
                var names = name.ReadSequence(tag);
                point.ThrowIfNotEmpty();
                name.ThrowIfNotEmpty();
                if (!names.HasData) return null;
                while (names.HasData)
                {
                    if (++count > 8) return null;
                    var text = names.ReadCharacterString(UniversalTagNumber.IA5String, new Asn1Tag(TagClass.ContextSpecific, 6));
                    if (text.Length > 2048 || !Uri.TryCreate(text, UriKind.Absolute, out var uri)) return null;
                    if (uri.Scheme == "https" || selected is null && uri.Scheme == "http") selected = uri;
                }
            }
            return selected;
        }
        catch (AsnContentException) { return null; }
    }
}
