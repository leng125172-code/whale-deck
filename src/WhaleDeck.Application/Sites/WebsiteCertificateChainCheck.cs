using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace WhaleDeck.Application.Sites;

public sealed record WebsiteCertificateChainReport(string LeafSha256, DateTimeOffset CheckedAtUtc,
    bool SystemChainTrusted, IReadOnlyList<string> TrustErrors, string RevocationStatus,
    IReadOnlyList<string> RevocationErrors, IReadOnlyList<string> BuiltChainSha256)
{
    public string TrustStore { get; } = "System";
    public string RevocationMode { get; } = "Offline";
    public bool NetworkChecksPerformed { get; }
    public bool HostnameChecked { get; }
}

/// <summary>Checks public certificates against this process's system roots and revocation cache.
/// This does not change a trust store, fetch issuer/CRL/OCSP URLs, or establish client trust.</summary>
public sealed class WebsiteCertificateChainCheck(TimeProvider clock)
{
    public WebsiteCertificateChainReport Check(string certificateChainPem, CancellationToken token = default) =>
        BuildPath(certificateChainPem, out _, token);

    internal WebsiteCertificateChainReport BuildPath(string certificateChainPem, out byte[][] path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var certificates = new List<X509Certificate2>();
        try
        {
            foreach (var pem in WebsiteCertificateMaterial.PublicCertificatePemBlocks(certificateChainPem))
            {
                token.ThrowIfCancellationRequested();
                certificates.Add(X509Certificate2.CreateFromPem(pem));
            }
            var information = WebsiteCertificateMaterial.InspectPublic(certificates[0], certificates.Skip(1).ToArray());
            var now = clock.GetUtcNow();
            using var trust = CreateChain(certificates, now, X509RevocationMode.NoCheck);
            var trusted = trust.Build(certificates[0]);
            token.ThrowIfCancellationRequested();
            using var revocation = CreateChain(certificates, now, X509RevocationMode.Offline);
            var cachedResult = revocation.Build(certificates[0]);
            token.ThrowIfCancellationRequested();
            var flags = revocation.ChainStatus.Aggregate(X509ChainStatusFlags.NoError, (value, status) => value | status.Status);
            var revocationStatus = flags.HasFlag(X509ChainStatusFlags.Revoked) ? "Revoked" :
                !trusted || !cachedResult ? "Unknown" : revocation.ChainElements.Count <= 1 ? "NotChecked" : "GoodFromCache";
            path = trusted ? trust.ChainElements.Select(item => item.Certificate.RawData).ToArray() : [];
            return new(information.Sha256, now, trusted, Errors(trust), revocationStatus, Errors(revocation),
                Array.AsReadOnly(trust.ChainElements.Select(element =>
                    element.Certificate.GetCertHashString(HashAlgorithmName.SHA256).ToLowerInvariant()).ToArray()));
        }
        catch (WebsiteCertificateException) { throw; }
        catch (Exception error) when (error is CryptographicException or ArgumentException or InvalidOperationException or
            System.Formats.Asn1.AsnContentException)
        {
            // Native provider messages and input material are not returned to callers.
            throw new WebsiteCertificateException("WEBSITE_CERTIFICATE_CHAIN_CHECK_FAILED");
        }
        finally
        {
            foreach (var certificate in certificates) certificate.Dispose();
        }
    }

    private static X509Chain CreateChain(List<X509Certificate2> certificates, DateTimeOffset now, X509RevocationMode mode)
    {
        var chain = new X509Chain();
        try
        {
            var policy = chain.ChainPolicy;
            policy.TrustMode = X509ChainTrustMode.System;
            policy.VerificationFlags = X509VerificationFlags.NoFlag;
            policy.VerificationTime = now.UtcDateTime;
            policy.DisableCertificateDownloads = true;
            policy.RevocationMode = mode;
            policy.RevocationFlag = X509RevocationFlag.ExcludeRoot;
            policy.UrlRetrievalTimeout = TimeSpan.FromSeconds(2);
            policy.ApplicationPolicy.Add(new Oid("1.3.6.1.5.5.7.3.1"));
            policy.ExtraStore.AddRange(certificates.Skip(1).ToArray());
            return chain;
        }
        catch
        {
            chain.Dispose();
            throw;
        }
    }

    private static System.Collections.ObjectModel.ReadOnlyCollection<string> Errors(X509Chain chain) => Array.AsReadOnly(chain.ChainStatus
        .Where(status => status.Status != X509ChainStatusFlags.NoError)
        .Select(status => status.Status.ToString()).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray());
}
