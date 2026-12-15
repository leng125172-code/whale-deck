using WhaleDeck.Application.Models;

namespace WhaleDeck.Application.Sites;

public sealed record WebsiteRuntimeView(bool Enabled, IReadOnlyList<SiteListener> Allocation, bool SupportsTls = false, bool SupportsTraffic = false, bool SupportsHomepageCheck = false, bool SupportsTransferLimits = false, bool SupportsHttpsRedirect = false);
public sealed record WebsiteDraftChange(string DisplayName, IReadOnlyList<SiteListener> Listeners,
    IReadOnlyList<string> Hostnames, bool IsDefault, long ExpectedVersion, WebsiteDraftTlsChange? Tls = null, bool AllowHttp01 = false, WebsiteTransferLimits? TransferLimits = null, WebsiteHttpsRedirect? HttpsRedirect = null);
public sealed record WebsitePublicationStatus(WebsiteDraftSnapshot Draft, long PublishedVersion, long HostVersion,
    WebsiteDraftSnapshot? PublishedDraft, bool HostBusy, WebsitePublicationView? ActivePublication, WebsitePublicationView? LatestPublication);
public sealed record WebsiteDraftPage(IReadOnlyList<WebsiteDraftSnapshot> Items, Guid? NextAfter);

public interface IWebsitePublicationStatusRepository
{
    Task<WebsiteDraftPage> ListOwnedDraftsAsync(TerminalActor actor, Guid? after, int take,
        Func<CancellationToken, Task> authorize, CancellationToken token);
    Task<WebsitePublicationStatus?> FindOwnedStatusAsync(TerminalActor actor, Guid siteId,
        Func<CancellationToken, Task> authorize, CancellationToken token);
}

/// <summary>BFF-owned website operations. Only confirmed metadata reaches the Worker; this service never calls Apply.</summary>
public sealed class WebsiteManagement(WebsitePublicationWorkerPolicy settings, WebsiteAuthorization authorization,
    IWebsiteDraftRepository drafts, IWebsitePublicationRepository publications, IWebsitePublicationPlanningRepository plans,
    IWebsitePublicationStatusRepository statuses, IWebsitePublicationPlanProtector protector, IWebsitePublicationPolicySource policies)
{
    public async Task<WebsiteRuntimeView> RuntimeAsync(TerminalActor actor, CancellationToken token)
    {
        await authorization.RequireAdministratorAsync(actor, token);
        if (!settings.Enabled) return new(false, []);
        var policy = await Policy(actor, token);
        return new(true, policy.Runtime.Allocation, policy.SupportsTls, policy.SupportsTraffic, policy.SupportsHomepageCheck, policy.SupportsTransferLimits, policy.SupportsHttpsRedirect);
    }

    public async Task<WebsiteDraftPage> ListAsync(TerminalActor actor, Guid? after, int take, CancellationToken token)
    {
        await authorization.RequireAdministratorAsync(actor, token);
        if (take is < 1 or > 100) throw new ArgumentException("WEBSITE_DRAFT_PAGE_INVALID");
        var result = await statuses.ListOwnedDraftsAsync(actor, after, take, ct => authorization.RequireAdministratorAsync(actor, ct), token);
        await authorization.RequireAdministratorAsync(actor, token);
        return result;
    }

    public async Task<WebsiteDraftSaveReceipt> FindSaveAsync(TerminalActor actor, Guid siteId, Guid key, CancellationToken token)
    {
        // A committed revision remains readable while the host Agent is unavailable.
        await authorization.RequireAdministratorAsync(actor, token);
        if (siteId == Guid.Empty || key == Guid.Empty) throw new ArgumentException("WEBSITE_DRAFT_INPUT_INVALID");
        var receipt = await drafts.FindSaveAsync(actor.Subject, actor.LoginBinding, siteId, key, token);
        await authorization.RequireAdministratorAsync(actor, token);
        if (receipt is null || receipt.SiteId != siteId) throw new KeyNotFoundException("WEBSITE_SAVE_NOT_FOUND");
        return receipt;
    }

    public async Task<WebsiteDraftWriteResult> DeleteDraftAsync(TerminalActor actor, Guid key, Guid siteId, long version, CancellationToken token)
    {
        await Require(actor, token);
        var current = await drafts.FindOwnedAsync(actor.Subject, siteId, token) ?? throw new KeyNotFoundException("WEBSITE_NOT_FOUND");
        await Require(actor, token);
        return await WriteAsync(actor, key, siteId, "DeleteDraft", new(current.DisplayName, current.Routing.Listeners,
            current.Routing.Hostnames, current.Routing.IsDefault, version, WebsiteDraftTls.Change(current.Tls), current.Routing.AllowHttp01, current.Routing.TransferLimits, current.Routing.HttpsRedirect), token);
    }

    public async Task<WebsitePublicationStatus> GetAsync(TerminalActor actor, Guid siteId, CancellationToken token)
    {
        await authorization.RequireAdministratorAsync(actor, token);
        if (siteId == Guid.Empty) throw new ArgumentException("WEBSITE_DRAFT_INPUT_INVALID");
        var result = await statuses.FindOwnedStatusAsync(actor, siteId, ct => authorization.RequireAdministratorAsync(actor, ct), token);
        await authorization.RequireAdministratorAsync(actor, token);
        return result ?? throw new KeyNotFoundException("WEBSITE_NOT_FOUND");
    }

    public async Task RequireHttp01Async(TerminalActor actor, WebsiteAcmeRequest request, CancellationToken token)
    {
        var runtime = await RuntimeAsync(actor, token);
        var status = await GetAsync(actor, request.SiteId, token);
        WebsiteHttp01.RequirePublished(status, runtime, request);
    }

    public async Task<WebsiteDraftWriteResult> WriteAsync(TerminalActor actor, Guid key, Guid siteId, string action,
        WebsiteDraftChange change, CancellationToken token)
    {
        await Require(actor, token);
        ArgumentNullException.ThrowIfNull(change);
        if (action == "Save") action = change.ExpectedVersion == 0 ? "Create" : "Replace";
        if (action is not ("Create" or "Replace" or "DeleteDraft")) throw new ArgumentException("WEBSITE_DRAFT_INPUT_INVALID");
        var policy = await Policy(actor, token);
        if ((change.Tls is not null || change.AllowHttp01) && action != "DeleteDraft" && !policy.SupportsTls)
            throw new InvalidOperationException("WEBSITE_HTTPS_PUBLICATION_UNAVAILABLE");
        if (change.HttpsRedirect is not null && action != "DeleteDraft" && !policy.SupportsHttpsRedirect)
            throw new InvalidOperationException("WEBSITE_HTTPS_REDIRECT_UNAVAILABLE");
        if (change.TransferLimits is not null && action != "DeleteDraft" && !policy.SupportsTransferLimits)
            throw new InvalidOperationException("WEBSITE_TRANSFER_LIMITS_UNAVAILABLE");
        var routing = new StaticSiteDefinition(siteId, change.Listeners, change.Hostnames, change.IsDefault)
        {
            AllowHttp01 = change.AllowHttp01,
            TransferLimits = change.TransferLimits,
            HttpsRedirect = change.HttpsRedirect
        };
        var command = WebsiteDraftWrite.Create(actor, key, action, change.ExpectedVersion, change.DisplayName,
            policy.Runtime.ContentRootId, routing, change.Tls);
        _ = StaticSiteRuntimePlan.CreateAllocated(StaticSiteConfiguration.Create([command.Routing], policy.ProtectedListeners), policy.Runtime.Allocation);
        return await drafts.WriteAsync(command, policy.ProtectedListeners, ct => Require(actor, ct), token);
    }

    public async Task<WebsitePublicationPlanView> PrepareAsync(TerminalActor actor, Guid key, Guid siteId,
        long draftVersion, long publishedVersion, long hostVersion, string action, CancellationToken token)
    {
        await Require(actor, token);
        var policy = await Policy(actor, token);
        return await new WebsitePublicationPlanning(authorization, plans, protector, policy)
            .PrepareAsync(actor, key, siteId, draftVersion, publishedVersion, hostVersion, action, token);
    }

    public async Task<WebsitePublicationView> ConfirmAsync(TerminalActor actor, Guid planId, string confirmation, bool confirmed, CancellationToken token)
    {
        await Require(actor, token);
        if (!confirmed) throw new ArgumentException("WEBSITE_PUBLICATION_EXPLICIT_CONFIRMATION_REQUIRED");
        // Reject another subject/login or malformed approval before querying the Agent.
        var claims = WebsitePublicationPlanning.Owned(protector, actor, confirmation);
        if (claims.Id != planId) throw new ArgumentException("WEBSITE_PUBLICATION_PLAN_MISMATCH");
        var policy = await Policy(actor, token);
        return await new WebsitePublicationPlanning(authorization, plans, protector, policy).ConfirmAsync(actor, confirmation, true, token);
    }

    public async Task<WebsitePublicationRegistrationView> ResolveAsync(TerminalActor actor, Guid planId, string confirmation, CancellationToken token)
    {
        await authorization.RequireAdministratorAsync(actor, token);
        var claims = WebsitePublicationPlanning.Owned(protector, actor, confirmation);
        if (claims.Id != planId) throw new ArgumentException("WEBSITE_PUBLICATION_PLAN_MISMATCH");
        return await plans.ResolveAsync(actor, claims, ct => authorization.RequireAdministratorAsync(actor, ct), token);
    }

    public async Task<WebsitePublicationView> PublicationAsync(TerminalActor actor, Guid id, CancellationToken token)
    {
        await authorization.RequireAdministratorAsync(actor, token);
        if (id == Guid.Empty) throw new ArgumentException("WEBSITE_PUBLICATION_INPUT_INVALID");
        var result = await publications.FindOwnedAsync(actor, id, token);
        await authorization.RequireAdministratorAsync(actor, token);
        return result ?? throw new KeyNotFoundException("WEBSITE_PUBLICATION_NOT_FOUND");
    }

    public async Task<WebsitePublicationView> CancelAsync(TerminalActor actor, Guid id, long version, CancellationToken token)
    {
        await authorization.RequireAdministratorAsync(actor, token);
        return await publications.CancelQueuedAsync(actor, id, version, ct => authorization.RequireAdministratorAsync(actor, ct), token);
    }

    private async Task<WebsitePublicationPolicy> Policy(TerminalActor actor, CancellationToken token)
    {
        // Every caller has authorized before this dependency; revalidate on return.
        var policy = await policies.GetWebsitePublicationPolicyAsync(token);
        await Require(actor, token);
        return policy;
    }
    private async Task Require(TerminalActor actor, CancellationToken token)
    {
        await authorization.RequireAdministratorAsync(actor, token);
        if (!settings.Enabled) throw new InvalidOperationException("WEBSITE_CENTER_DISABLED");
    }
}
