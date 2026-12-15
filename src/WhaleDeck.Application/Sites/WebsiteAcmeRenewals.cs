using WhaleDeck.Application.Abstractions;
using WhaleDeck.Application.Models;

namespace WhaleDeck.Application.Sites;

public sealed record WebsiteRenewalView(long Revision, string State, DateTimeOffset? DueAtUtc);
public sealed record WebsiteRenewalChange(Guid OrderId, Guid CertificateId, long CertificateVersion,
    long Revision, bool Enabled);
public sealed record WebsiteRenewalClaim(string Owner, Guid CertificateId, long Revision, Guid Lease);
public sealed record WebsiteRenewalJob(WebsiteRenewalClaim Claim, TerminalActor Approver,
    WebsiteAcmeRequest Request, string DisplayName, string InstanceId, string Host, string Root, string Topology)
{
    public override string ToString() => "ACME renewal [omitted]";
}

public interface IWebsiteAcmeRenewalStore
{
    Task<WebsiteRenewalView> ChangeAsync(TerminalActor actor, WebsiteRenewalChange change, WebsitePublicationPolicy? policy,
        Func<CancellationToken, Task> authorize, CancellationToken token);
    Task<WebsiteRenewalClaim?> ClaimDueAsync(CancellationToken token);
    Task<WebsiteRenewalJob> LoadAsync(WebsiteRenewalClaim claim, CancellationToken token);
    Task RequireClaimAsync(WebsiteRenewalClaim claim, CancellationToken token);
    Task EndAsync(WebsiteRenewalClaim claim, bool interrupted, CancellationToken token);
    Task SaveRenewedAsync(WebsiteRenewalJob job, WebsitePublicationPolicy policy, Func<CancellationToken, Task> authorize,
        CancellationToken token);
}

public sealed class WebsiteAcmeRenewals(WebsiteAuthorization authorization, IPrivilegedIdentityDirectory identity,
    IWebsiteAcmeRenewalStore store, IWebsiteAcmeOrders orders, WebsitePublicationWorkerPolicy settings,
    IWebsitePublicationPolicySource policies, IWebsiteHttp01Gateway gateway, TimeProvider clock)
{
    public static DateTimeOffset RenewalDate(DateTimeOffset start, DateTimeOffset end)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(end, start);
        return end - TimeSpan.FromTicks(Math.Min(TimeSpan.FromDays(30).Ticks, (end - start).Ticks / 3));
    }

    public async Task<WebsiteRenewalView> ChangeAsync(TerminalActor actor, WebsiteRenewalChange change,
        bool confirmed, CancellationToken token)
    {
        if (!confirmed || change.OrderId == Guid.Empty || change.CertificateId == Guid.Empty ||
            change.CertificateVersion is < 1 or long.MaxValue || change.Revision is < 0 or long.MaxValue)
            throw new ArgumentException("WEBSITE_ACME_REQUEST_INVALID");
        Task Check(CancellationToken ct) => authorization.RequireAdministratorAsync(actor, ct);
        await Check(token);
        WebsitePublicationPolicy? policy = null;
        if (change.Enabled)
        {
            if (!settings.Enabled) throw new InvalidOperationException("WEBSITE_CENTER_DISABLED");
            await gateway.RequireSupportAsync(token);
            policy = await policies.GetWebsitePublicationPolicyAsync(token);
        }
        return await store.ChangeAsync(actor, change, policy, Check, token);
    }

    public async Task<bool> ProcessNextAsync(CancellationToken stopping)
    {
        if (!settings.Enabled) return false;
        var claim = await store.ClaimDueAsync(stopping);
        if (claim is null) return false;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stopping);
            timeout.CancelAfter(TimeSpan.FromMinutes(14));
            await Renew(await store.LoadAsync(claim, timeout.Token), timeout.Token);
            return true;
        }
        catch
        {
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await store.EndAsync(claim, stopping.IsCancellationRequested, cleanup.Token);
            throw;
        }
    }

    private async Task Renew(WebsiteRenewalJob job, CancellationToken token)
    {
        // The protected opt-in is limited to this one order. The original login binding is
        // provenance for the signed challenge and change receipt, never proof of a live session.
        var actor = job.Approver;
        async Task CurrentAdmin(CancellationToken ct)
        {
            var current = await identity.ResolveForPrivilegedActionAsync(job.Claim.Owner, actor.Name, ct);
            if (current.Subject != job.Claim.Owner || !current.IsAdministrator || current.PermissionExpiresAtUtc <= clock.GetUtcNow())
                throw new UnauthorizedAccessException("WEBSITE_RENEWAL_ADMINISTRATOR_REQUIRED");
        }
        await store.RequireClaimAsync(job.Claim, token);
        await CurrentAdmin(token);
        await gateway.RequireSupportAsync(token);
        var policy = await policies.GetWebsitePublicationPolicyAsync(token);
        var runtime = policy.Runtime;
        if (runtime.HostResourceId != job.Host || runtime.ContentRootId != job.Root ||
            runtime.InstanceId != job.InstanceId || runtime.TopologySha256 != job.Topology)
            throw new InvalidOperationException("WEBSITE_PUBLICATION_RUNTIME_CHANGED");
        var route = await orders.RouteAsync(actor, job.Request, policy, token);
        async Task Check(CancellationToken ct)
        {
            await CurrentAdmin(ct);
            await orders.RequireRouteAsync(route, policy, ct);
            await store.RequireClaimAsync(job.Claim, ct);
        }
        var status = await orders.SubmitAsync(actor, job.Request, Check, token);
        if (status.State == "ReceiptPending")
            status = await orders.ReviewAsync(actor, job.Request, Check, token);
        if (status.State == "Ordered")
        {
            using var issued = await orders.CompleteAsync(actor, job.Request,
                new WebsiteAcmeIssuance.Challenges(gateway, route, Check), Check, token);
        }
        else if (status.State != "Issued") throw new InvalidOperationException("WEBSITE_ACME_CHANGED");
        await Check(token);
        await store.SaveRenewedAsync(job, policy, CurrentAdmin, token);
    }
}
