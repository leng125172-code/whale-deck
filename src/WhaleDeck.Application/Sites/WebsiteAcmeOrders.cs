using WhaleDeck.Application.Models;

namespace WhaleDeck.Application.Sites;

public sealed record WebsiteAcmeRequest(Guid Id, Guid SiteId, long PublishedVersion, Guid CertificateId,
    long ExpectedCertificateVersion, IReadOnlyList<string> Domains, string? AcceptedTerms)
{
    public WebsiteAcmeRequest Normalize()
    {
        if (Id == Guid.Empty || SiteId == Guid.Empty || CertificateId == Guid.Empty || PublishedVersion < 1 ||
            ExpectedCertificateVersion is < 0 or long.MaxValue || AcceptedTerms is { Length: > 2048 })
            throw new ArgumentException("WEBSITE_ACME_REQUEST_INVALID");
        return this with { Domains = Array.AsReadOnly(WebsiteAcmeNames.Normalize(Domains)) };
    }
}

public sealed record WebsiteAcmeStatus(WebsiteAcmeRequest Request, string State, DateTimeOffset UpdatedAtUtc);

public sealed record WebsiteAcmeVerification(TerminalActor Actor, WebsiteAcmeRequest Request, Guid Lease,
    string RuntimeInstanceId, string Generation)
{
    public override string ToString() => "ACME verification [omitted]";
}

public interface IWebsiteAcmeOrders
{
    Task<WebsiteAcmeStatus> EnqueueAsync(TerminalActor actor, WebsiteAcmeRoute route,
        Func<CancellationToken, Task> authorize, CancellationToken token);
    Task<WebsiteAcmeVerification?> ClaimAsync(CancellationToken token);
    Task FinishAttemptAsync(WebsiteAcmeVerification job, bool interrupted, CancellationToken token);
    Task<WebsiteAcmeRoute> RouteAsync(TerminalActor actor, WebsiteAcmeRequest request, WebsitePublicationPolicy policy, CancellationToken token);
    Task RequireRouteAsync(WebsiteAcmeRoute route, WebsitePublicationPolicy policy, CancellationToken token);
    Task<WebsiteAcmePage> ListAsync(string owner, Guid? after, CancellationToken token);
    Task<WebsiteAcmeStatus> ReviewAsync(TerminalActor actor, WebsiteAcmeRequest request,
        Func<CancellationToken, Task> authorize, CancellationToken token);
    Task<WebsiteAcmeStatus> CloseAsync(TerminalActor actor, Guid id, Guid certificateId, string expectedState,
        Func<CancellationToken, Task> authorize, CancellationToken token);
    Task<WebsiteAcmeStatus> SubmitAsync(TerminalActor actor, WebsiteAcmeRequest request,
        Func<CancellationToken, Task> authorize, CancellationToken token);
    Task<WebsiteAcmeStatus> ReadAsync(TerminalActor actor, Guid id,
        Func<CancellationToken, Task> authorize, CancellationToken token);
    Task<WebsiteCertificateResult> StoreAsync(TerminalActor actor, Guid id, string displayName, WebsitePublicationPolicy policy,
        Func<CancellationToken, Task> authorize, CancellationToken token);
    Task<WebsiteCertificateMaterial> CompleteAsync(TerminalActor actor, WebsiteAcmeRequest request,
        IWebsiteAcmeChallenges challenges, Func<CancellationToken, Task> authorize, CancellationToken token,
        Guid? verificationLease = null);
}
