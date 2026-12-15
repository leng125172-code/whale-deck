using WhaleDeck.Application.Models;

namespace WhaleDeck.Application.Sites;

/// <summary>An immutable dispatch, rebuilt from committed metadata and installed server policy.</summary>
public sealed class WebsitePublicationDispatch
{
    public Guid OperationId { get; }
    public Guid LeaseToken { get; }
    public Guid IdempotencyKey { get; }
    public Guid SiteId { get; }
    public Guid DraftRevisionId { get; }
    public string Action { get; }
    public long DraftVersion { get; }
    public long ExpectedPublishedVersion { get; }
    public long ExpectedHostVersion { get; }
    public string ActorSubject { get; }
    public string LoginBinding { get; }
    public string RequestSha256 { get; }
    public WebsiteRuntimeBinding Runtime { get; }
    public string PreviousGeneration { get; }
    public string TargetGeneration { get; }
    public string TargetJson { get; }
    public string TargetSha256 { get; }
    public string BeforeJson { get; }
    public string BeforeSha256 { get; }
    public StaticSiteRuntimePlan Plan { get; }
    public DateTimeOffset StartedAtUtc { get; }
    public bool RequiresTls { get; }
    public bool RequiresHttpsRedirect { get; }
    public bool RequiresTransferLimits { get; }
    public bool RequiresCertificateStage { get; }

    private WebsitePublicationDispatch(WebsitePublicationLease lease, WebsitePublicationPolicy policy, StaticSiteRuntimePlan plan, long draftVersion)
    {
        var row = lease.Intent;
        OperationId = row.Id; LeaseToken = lease.Token; ActorSubject = row.ActorSubject; LoginBinding = row.LoginBinding;
        RequestSha256 = row.RequestSha256; Runtime = policy.Runtime; PreviousGeneration = row.PreviousGeneration;
        TargetGeneration = row.TargetGeneration; TargetJson = row.TargetJson; TargetSha256 = row.TargetSha256; Plan = plan;
        IdempotencyKey = row.IdempotencyKey; SiteId = row.SiteId; DraftRevisionId = row.DraftRevisionId; Action = row.Action;
        DraftVersion = draftVersion; ExpectedPublishedVersion = row.ExpectedPublishedVersion; ExpectedHostVersion = row.ExpectedHostVersion;
        BeforeJson = row.BeforeJson; BeforeSha256 = row.BeforeSha256;
        StartedAtUtc = row.RootStartedAtUtc!.Value;
        var target = WebsitePublicationData.Read(row.TargetJson, row.TargetSha256);
        var sites = WebsitePublicationData.Read(row.BeforeJson, row.BeforeSha256).Concat(target).ToArray();
        RequiresTls = sites.Any(site => site.Draft.Tls is not null);
        RequiresHttpsRedirect = sites.Any(site => site.Draft.Routing.HttpsRedirect is not null);
        RequiresTransferLimits = sites.Any(site => site.Draft.Routing.TransferLimits is not null);
        RequiresCertificateStage = row.Action == "Publish" && target
            .Single(site => site.Draft.SiteId == row.SiteId).Draft.Tls is not null;
    }

    public static WebsitePublicationDispatch Create(TerminalActor actor, WebsitePublicationLease lease, WebsitePublicationPolicy policy)
        => CreateCore(actor, lease, policy, false);

    internal static WebsitePublicationDispatch ForCertificateStage(TerminalActor actor, WebsitePublicationLease lease, WebsitePublicationPolicy policy)
        => CreateCore(actor, lease, policy, true);

    private static WebsitePublicationDispatch CreateCore(TerminalActor actor, WebsitePublicationLease lease, WebsitePublicationPolicy policy, bool certificateStage)
    {
        ArgumentNullException.ThrowIfNull(lease); ArgumentNullException.ThrowIfNull(policy);
        WebsitePublicationData.Actor(actor);
        var row = lease.Intent ?? throw WebsitePublicationData.Invalid();
        var runtime = policy.Runtime;
        if (row.ActorSubject != actor.Subject || row.LoginBinding != actor.LoginBinding || row.Id == Guid.Empty || row.SiteId == Guid.Empty ||
            row.DraftRevisionId == Guid.Empty || row.IdempotencyKey == Guid.Empty || lease.Token == Guid.Empty || row.LeaseToken != lease.Token ||
            row.RootStartedAtUtc is null || row.RootStartedAtUtc < row.CreatedAtUtc || row.State is not ("Executing" or "Unknown") ||
            row.Action is not ("Publish" or "Unpublish") || !WebsitePublicationData.Hex(row.RequestSha256) ||
            row.ExpectedHostVersion < 0 || row.ExpectedPublishedVersion < 0 ||
            row.HostResourceId != runtime.HostResourceId || row.ContentRootId != runtime.ContentRootId ||
            row.RuntimeInstanceId != runtime.InstanceId || row.TopologySha256 != runtime.TopologySha256 ||
            !WebsitePublicationData.Allocation(row).SequenceEqual(runtime.Allocation)) throw WebsitePublicationData.Invalid();
        var before = WebsitePublicationData.Read(row.BeforeJson, row.BeforeSha256);
        var target = WebsitePublicationData.Read(row.TargetJson, row.TargetSha256);
        if (before.Concat(target).Any(site => site.Draft.ContentRootId != runtime.ContentRootId) ||
            WebsitePublicationData.Serialize(before.Where(site => site.Draft.SiteId != row.SiteId).ToArray()) !=
            WebsitePublicationData.Serialize(target.Where(site => site.Draft.SiteId != row.SiteId).ToArray())) throw WebsitePublicationData.Invalid();
        var selected = (row.Action == "Publish" ? target : before).SingleOrDefault(site => site.Draft.SiteId == row.SiteId);
        if (selected is null || selected.DraftRevisionId != row.DraftRevisionId ||
            row.Action == "Unpublish" && target.Any(site => site.Draft.SiteId == row.SiteId)) throw WebsitePublicationData.Invalid();
        var previous = certificateStage || policy.SupportsTls ? WebsitePublicationData.ApprovalPlan(before, runtime.Allocation, policy.ProtectedListeners) :
            WebsitePublicationData.Plan(before, runtime.Allocation, policy.ProtectedListeners);
        var plan = certificateStage || policy.SupportsTls ? WebsitePublicationData.ApprovalPlan(target, runtime.Allocation, policy.ProtectedListeners) :
            WebsitePublicationData.Plan(target, runtime.Allocation, policy.ProtectedListeners);
        if (plan.Generation != row.TargetGeneration || plan.TopologySha256 != runtime.TopologySha256 ||
            (row.ExpectedHostVersion == 0 ? before.Length != 0 || row.PreviousGeneration != WebsitePublicationData.Bootstrap :
                previous.Generation != row.PreviousGeneration)) throw WebsitePublicationData.Invalid();
        var draftVersion = lease.ApprovedDraftVersion ?? (row.Action == "Publish" ? selected.Draft.Version : throw WebsitePublicationData.Invalid());
        var command = WebsitePublicationCommand.Create(actor, row.IdempotencyKey, row.SiteId, draftVersion,
            row.ExpectedPublishedVersion, row.ExpectedHostVersion, row.Action, runtime);
        if (command.Id != row.Id || command.RequestSha256 != row.RequestSha256 ||
            row.Action == "Publish" && draftVersion != selected.Draft.Version) throw WebsitePublicationData.Invalid();
        return new(lease, policy, plan, draftVersion);
    }

    public void RequireReceipt(WebsitePublicationReceipt receipt)
    {
        ArgumentNullException.ThrowIfNull(receipt);
        if (receipt.OperationId != OperationId || receipt.RuntimeInstanceId != Runtime.InstanceId ||
            receipt.PreviousGeneration != PreviousGeneration || receipt.TargetGeneration != TargetGeneration ||
            receipt.TopologySha256 != Runtime.TopologySha256 || receipt.Outcome is not ("Applied" or "Restored" or "Unknown"))
            throw WebsitePublicationData.Invalid();
    }
}

public sealed record WebsitePublicationRootObservation(string State, bool HasUnresolvedIntent, string RuntimeMatch,
    WebsitePublicationReceipt? Receipt);
public sealed record WebsitePublicationReconciliation(string RootState, bool HasUnresolvedIntent, string RuntimeMatch,
    WebsitePublicationView? Publication);

/// <summary>Private host transport. An observation must never apply, reload, restore or discard work.</summary>
public interface IWebsitePublicationGateway
{
    Task<WebsitePublicationReceipt> ApplyAsync(WebsitePublicationDispatch dispatch, CancellationToken token);
    Task<WebsitePublicationRootObservation> InspectAsync(WebsitePublicationDispatch dispatch, CancellationToken token);
}

/// <summary>
/// Commits the once-only start before host dispatch. Any lost response leaves the SQL fence in place.
/// Retrying Execute fails at StartConfirmed; reconciliation only reads permanent host evidence.
/// Not registered as a worker until the installed private transport is available.
/// </summary>
public sealed class WebsitePublicationExecution(WebsiteAuthorization authorization, IWebsitePublicationRepository repository,
    IWebsitePublicationGateway gateway, WebsitePublicationPolicy policy, WebsitePublicationCertificateStaging? staging = null)
{
    public async Task<WebsitePublicationView> ExecuteConfirmedAsync(TerminalActor actor, Guid id, long version, CancellationToken token)
    {
        await authorization.RequireAdministratorAsync(actor, token);
        WebsitePublicationLease lease;
        if ((policy.SupportsTls || policy.SupportsTransferLimits) && repository is IWebsiteTlsPublicationRepository tls)
        {
            var result = await tls.StartTlsAsync(actor, id, version, policy, ct => authorization.RequireAdministratorAsync(actor, ct), token);
            if (result is WebsitePublicationStart.Cancelled cancelled) return cancelled.Publication;
            lease = ((WebsitePublicationStart.Started)result).Lease;
        }
        else lease = await repository.StartConfirmedAsync(actor, id, version, ct => authorization.RequireAdministratorAsync(actor, ct), token);
        var dispatch = WebsitePublicationDispatch.Create(actor, lease, policy);
        await authorization.RequireAdministratorAsync(actor, token);
        if (dispatch.RequiresCertificateStage)
        {
            if (staging is null) throw new InvalidOperationException("WEBSITE_CERTIFICATE_DELIVERY_UNAVAILABLE");
            _ = await staging.StageAsync(actor, id, lease.Token, policy, token);
            await authorization.RequireAdministratorAsync(actor, token);
        }
        var receipt = await gateway.ApplyAsync(dispatch, token);
        dispatch.RequireReceipt(receipt);
        await authorization.RequireAdministratorAsync(actor, token);
        return await repository.FinishAsync(actor, id, lease.Token, receipt, ct => authorization.RequireAdministratorAsync(actor, ct), token);
    }

    public async Task<WebsitePublicationReconciliation> ReconcileAsync(TerminalActor actor, Guid id, CancellationToken token)
    {
        await authorization.RequireAdministratorAsync(actor, token);
        var lease = await repository.ReadConfirmedExecutionAsync(actor, id, ct => authorization.RequireAdministratorAsync(actor, ct), token);
        var dispatch = WebsitePublicationDispatch.Create(actor, lease, policy);
        await authorization.RequireAdministratorAsync(actor, token);
        var observed = await gateway.InspectAsync(dispatch, token);
        RequireObservation(dispatch, observed);
        await authorization.RequireAdministratorAsync(actor, token);
        // A stored receipt alongside a pending journal still needs explicit Root recovery.
        // Unregistered does not fence an already queued or delayed host call.
        if (observed.State != "Settled") return new(observed.State, observed.HasUnresolvedIntent, observed.RuntimeMatch, null);
        var publication = await repository.FinishAsync(actor, id, lease.Token, observed.Receipt!,
            ct => authorization.RequireAdministratorAsync(actor, ct), token);
        return new(observed.State, false, observed.RuntimeMatch, publication);
    }

    private static void RequireObservation(WebsitePublicationDispatch dispatch, WebsitePublicationRootObservation observed)
    {
        ArgumentNullException.ThrowIfNull(observed);
        if (observed.Receipt is not null)
        {
            dispatch.RequireReceipt(observed.Receipt);
            if (observed.Receipt.Outcome == "Unknown") throw WebsitePublicationData.Invalid();
        }
        var valid = observed.State switch
        {
            "Unregistered" => !observed.HasUnresolvedIntent && observed.Receipt is null && observed.RuntimeMatch == "NotObserved",
            "Settled" => !observed.HasUnresolvedIntent && observed.Receipt is not null && observed.RuntimeMatch == "NotObserved",
            "Pending" => observed.HasUnresolvedIntent && observed.Receipt is null && observed.RuntimeMatch is "Target" or "Previous" or "Unknown",
            "PendingReceipt" => observed.HasUnresolvedIntent && observed.Receipt is not null && observed.RuntimeMatch is "Target" or "Previous" or "Unknown",
            _ => false
        };
        if (!valid) throw WebsitePublicationData.Invalid();
    }
}
