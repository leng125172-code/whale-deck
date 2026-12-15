using WhaleDeck.Application.Models;

namespace WhaleDeck.Application.Sites;

public sealed record WebsiteAcmeOrderView(Guid Id, Guid SiteId, Guid CertificateId, long PublishedVersion,
    long ExpectedCertificateVersion, IReadOnlyList<string> Domains, string State, DateTimeOffset UpdatedAtUtc)
{
    public WebsiteRenewalView? Renewal { get; init; }
    public static readonly TimeSpan CloseDelay = TimeSpan.FromMinutes(10);
    public DateTimeOffset? CloseAfterUtc => State is "Submitting" or "ReceiptPending" ? UpdatedAtUtc + CloseDelay : null;
}
public sealed record WebsiteAcmePage(IReadOnlyList<WebsiteAcmeOrderView> Items, Guid? NextAfter);

public sealed class WebsiteAcmeManagement(WebsiteAuthorization authorization, IWebsiteAcmeOrders orders,
    WebsitePublicationWorkerPolicy settings, IWebsitePublicationPolicySource policies)
{
    public async Task<WebsiteAcmePage> ListAsync(TerminalActor actor, Guid? after, CancellationToken token)
    {
        await authorization.RequireAdministratorAsync(actor, token);
        if (after == Guid.Empty) throw new ArgumentException("WEBSITE_ACME_REQUEST_INVALID");
        var page = await orders.ListAsync(actor.Subject, after, token);
        await authorization.RequireAdministratorAsync(actor, token);
        return page;
    }

    public async Task<WebsiteCertificateResult> StoreAsync(TerminalActor actor, Guid id, Guid certificateId,
        long expectedVersion, string displayName, bool confirmed, CancellationToken token)
    {
        Task Authorize(CancellationToken ct) => authorization.RequireAdministratorAsync(actor, ct);
        await Authorize(token);
        if (!settings.Enabled) throw new InvalidOperationException("WEBSITE_CENTER_DISABLED");
        if (!confirmed || id == Guid.Empty || certificateId == Guid.Empty || expectedVersion is < 0 or long.MaxValue)
            throw new ArgumentException("WEBSITE_ACME_REQUEST_INVALID");
        var status = await orders.ReadAsync(actor, id, Authorize, token);
        if (status.Request.CertificateId != certificateId || status.Request.ExpectedCertificateVersion != expectedVersion)
            throw new InvalidOperationException("WEBSITE_ACME_CHANGED");
        var policy = await policies.GetWebsitePublicationPolicyAsync(token);
        await Authorize(token);
        return await orders.StoreAsync(actor, id, displayName, policy, Authorize, token);
    }
}
