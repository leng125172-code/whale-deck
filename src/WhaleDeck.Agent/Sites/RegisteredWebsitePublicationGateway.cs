using System.Runtime.Versioning;
using WhaleDeck.Application.Sites;

namespace WhaleDeck.Agent.Sites;

/// <summary>
/// Server-owned host endpoint. Only the registered-runtime factory can construct it.
/// The authorization callback must check the current caller; this is not a public RPC registration.
/// </summary>
[SupportedOSPlatform("linux")]
public sealed partial class RegisteredWebsitePublicationGateway : IWebsitePublicationGateway
{
    private readonly StaticSitePublication _publication;
    private readonly DockerStaticSiteRuntime _runtime;
    private readonly SitePublicationFiles _files;
    private readonly RegisteredSiteContent _content;
    private readonly string _user;
    private readonly WebsitePublicationPolicy _policy;
    private readonly Func<WebsitePublicationDispatch, CancellationToken, Task> _authorize;
    public WebsiteRuntimeBinding Binding => _policy.Runtime;
    internal WebsitePublicationPolicy Policy => _policy;

    internal RegisteredWebsitePublicationGateway(string root, DockerStaticSiteRuntime runtime, RegisteredSiteContent content,
        string user, WebsitePublicationPolicy policy, Func<WebsitePublicationDispatch, CancellationToken, Task> authorize)
    {
        _content = content; _user = user; _policy = policy; _authorize = authorize; _runtime = runtime;
        _publication = new(root, runtime);
        _files = new(root);
    }

    internal async Task<bool> BindRequestAsync(WebsitePublicationDispatch dispatch, string bodySha256, bool reserve, CancellationToken token)
    {
        RequireBinding(dispatch);
        if (bodySha256.Length != 64 || bodySha256.Any(c => !char.IsAsciiDigit(c) && c is not (>= 'A' and <= 'F')))
            throw WebsitePublicationData.Invalid();
        await SitePublicationFiles.ProcessGate.WaitAsync(token);
        try
        {
            using var locked = _files.Lock();
            await Authorize(dispatch, token);
            var path = "dispatches/" + dispatch.OperationId.ToString("N") + ".json";
            var binding = new DispatchBinding(1, dispatch.OperationId, dispatch.ActorSubject, dispatch.LoginBinding, dispatch.RequestSha256, bodySha256);
            if (_files.Exists(path))
            {
                if (_files.ReadJson<DispatchBinding>(path) != binding) throw new InvalidOperationException("WEBSITE_PUBLICATION_REQUEST_REBOUND");
                return true;
            }
            if (!reserve) return false;
            if (_files.Exists("pending.json") || _files.Exists("receipts/" + dispatch.OperationId.ToString("N") + ".json"))
                throw new InvalidOperationException("WEBSITE_PUBLICATION_REQUEST_BINDING_MISSING");
            _files.RequireDispatchCapacity();
            token.ThrowIfCancellationRequested();
            _files.WriteJson(path, binding);
            return true;
        }
        finally { SitePublicationFiles.ProcessGate.Release(); }
    }

    internal Task<IReadOnlyList<WebsiteVisit>> ReadTrafficAsync(Guid id, CancellationToken token) =>
        _runtime.ReadTrafficAsync(id, token);

    internal async Task CheckReadyAsync(CancellationToken token)
    {
        _content.RequireReadable(_user);
        await _runtime.CheckIdentityAsync(token);
        _content.RequireReadable(_user);
    }

    internal async Task CheckHttp01Async(StaticSiteRuntimePlan plan, CancellationToken token)
    {
        if (!_policy.SupportsTls || plan.TopologySha256 != Binding.TopologySha256)
            throw new InvalidOperationException("WEBSITE_PUBLICATION_RUNTIME_CHANGED");
        await CheckReadyAsync(token);
        await SitePublicationFiles.ProcessGate.WaitAsync(token);
        try
        {
            using var locked = _files.Lock(existingOnly: true);
            StaticSitePublication.RequireCertificateStageState(_files, plan.Generation, Binding.TopologySha256);
        }
        finally { SitePublicationFiles.ProcessGate.Release(); }
    }

    internal IWebsiteAcmeChallenges Http01Publisher(StaticSiteRuntimePlan plan, Guid siteId,
        Func<CancellationToken, Task> authorize) => new SiteAcmeHttpPublisher(_files.Root, plan, siteId, authorize);

    internal async Task<WebsiteCertificateStageReceipt> StageCertificateAsync(WebsitePublicationCertificateStage stage,
        WebsiteCertificateDeliveryCipher cipher, TimeProvider clock, CancellationToken token)
    {
        var dispatch = stage.Dispatch;
        RequireRuntimeBinding(dispatch);
        var store = new SiteTlsCertificateStore(_files.Root, Binding.HostResourceId, Binding.ContentRootId, Binding.InstanceId);
        var result = await store.StageAsync(stage.Expected, stage.Envelope, dispatch.Plan, cipher, clock, async ct =>
        {
            await Authorize(dispatch, ct);
            stage.RequireCurrent(clock);
            StaticSitePublication.RequireCertificateStageState(_files, dispatch.PreviousGeneration, Binding.TopologySha256);
        }, token);
        var receipt = new WebsiteCertificateStageReceipt(result.OperationId, result.InstanceId, result.TargetGeneration,
            result.CertificateId, result.CertificateVersion, result.PublicSha256, result.State);
        stage.RequireReceipt(receipt);
        return receipt;
    }

    private sealed record DispatchBinding(int SchemaVersion, Guid OperationId, string ActorSubject, string LoginBinding,
        string RequestSha256, string BodySha256);

    public async Task<WebsitePublicationReceipt> ApplyAsync(WebsitePublicationDispatch dispatch, CancellationToken token)
    {
        RequireBinding(dispatch);
        var receipt = await _publication.PublishAsync(dispatch.OperationId, dispatch.PreviousGeneration, dispatch.Plan,
            ct => Authorize(dispatch, ct), token);
        var result = new WebsitePublicationReceipt(receipt.OperationId, receipt.InstanceId, receipt.PreviousGeneration,
            receipt.TargetGeneration, receipt.TopologySha256, receipt.Outcome);
        dispatch.RequireReceipt(result);
        return result;
    }

    public async Task<WebsitePublicationRootObservation> InspectAsync(WebsitePublicationDispatch dispatch, CancellationToken token)
    {
        RequireBinding(dispatch); await Authorize(dispatch, token);
        var result = await _publication.InspectOperationAsync(dispatch.OperationId, dispatch.PreviousGeneration, dispatch.Plan, token);
        await Authorize(dispatch, token);
        var receipt = result.Receipt is null ? null : new WebsitePublicationReceipt(result.Receipt.OperationId, result.Receipt.InstanceId,
            result.Receipt.PreviousGeneration, result.Receipt.TargetGeneration, result.Receipt.TopologySha256, result.Receipt.Outcome);
        if (receipt is not null) dispatch.RequireReceipt(receipt);
        return new(result.State, result.HasUnresolvedIntent, result.RuntimeMatch, receipt);
    }

    private void RequireBinding(WebsitePublicationDispatch dispatch)
    {
        RequireRuntimeBinding(dispatch);
        var sites = WebsitePublicationData.Read(dispatch.TargetJson, dispatch.TargetSha256);
        if (sites.Any(site => site.Draft.ContentRootId != Binding.ContentRootId) ||
            (_policy.SupportsTls ? WebsitePublicationData.ApprovalPlan(sites, Binding.Allocation, _policy.ProtectedListeners) :
                WebsitePublicationData.Plan(sites, Binding.Allocation, _policy.ProtectedListeners)).Generation != dispatch.TargetGeneration)
            throw WebsitePublicationData.Invalid();
    }

    private void RequireRuntimeBinding(WebsitePublicationDispatch dispatch)
    {
        ArgumentNullException.ThrowIfNull(dispatch);
        if (dispatch.Runtime.HostResourceId != Binding.HostResourceId || dispatch.Runtime.ContentRootId != Binding.ContentRootId ||
            dispatch.Runtime.InstanceId != Binding.InstanceId || dispatch.Runtime.TopologySha256 != Binding.TopologySha256 ||
            !dispatch.Runtime.Allocation.SequenceEqual(Binding.Allocation)) throw new InvalidOperationException("WEBSITE_PUBLICATION_RUNTIME_CHANGED");
    }

    private async Task Authorize(WebsitePublicationDispatch dispatch, CancellationToken token)
    {
        token.ThrowIfCancellationRequested(); _content.RequireReadable(_user);
        await _authorize(dispatch, token);
        await _runtime.CheckIdentityAsync(token);
        token.ThrowIfCancellationRequested(); _content.RequireReadable(_user);
    }
}
