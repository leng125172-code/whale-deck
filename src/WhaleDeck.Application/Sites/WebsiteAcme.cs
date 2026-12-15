using System.Net;
using System.Security.Cryptography;

namespace WhaleDeck.Application.Sites;

public sealed record WebsiteAcmeOrder(Uri Account, Uri Order);
public sealed record WebsiteAcmeChallenge(string Hostname, string Token, string KeyAuthorization)
{
    public override string ToString() => "HTTP-01 challenge [omitted]";
}

public interface IWebsiteAcmeChallenges
{
    // The publisher must preflight ownership and listener routing. Release only this exact challenge.
    Task<IAsyncDisposable> PublishAsync(WebsiteAcmeChallenge challenge, CancellationToken token);
}

public interface IWebsiteAcmeClient
{
    Uri DirectoryUrl { get; }
    Task<string?> TermsAsync(CancellationToken token);

    // Both keys are caller-owned. Save the returned order before starting domain validation.
    Task<WebsiteAcmeOrder> OrderAsync(ECDsa account, IReadOnlyList<string> domains, string? acceptedTerms,
        Func<CancellationToken, Task> authorize, CancellationToken token, Func<CancellationToken, Task>? beforeSubmit = null,
        Func<WebsiteAcmeOrder, CancellationToken, Task>? onReceipt = null);

    Task CheckReceiptAsync(WebsiteAcmeOrder order, ECDsa account, IReadOnlyList<string> domains,
        Func<CancellationToken, Task> authorize, CancellationToken token);

    Task<WebsiteCertificateMaterial> CompleteAsync(WebsiteAcmeOrder order, ECDsa account, ECDsa certificate,
        IReadOnlyList<string> domains, IWebsiteAcmeChallenges challenges, Func<CancellationToken, Task> authorize,
        CancellationToken token);
}

public static class WebsiteAcmeNames
{
    public static string[] Normalize(IReadOnlyList<string> domains)
    {
        if (domains is null || domains.Count is < 1 or > 16) throw Invalid();
        string[] result;
        try
        {
            result = domains.Select(name => WebsiteCertificateMaterial.NormalizeName(name, allowWildcard: false))
                .Order(StringComparer.Ordinal).ToArray();
        }
        catch (WebsiteCertificateException) { throw Invalid(); }
        if (result.Any(name => !name.Contains('.') || IPAddress.TryParse(name, out _)) ||
            result.Distinct(StringComparer.Ordinal).Count() != result.Length) throw Invalid();
        return result;
    }

    private static ArgumentException Invalid() => new("WEBSITE_ACME_DOMAINS_INVALID");
}
