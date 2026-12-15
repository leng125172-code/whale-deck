using System.Runtime.Versioning;
using System.Text.Json;
using Grpc.Core;
using Google.Protobuf;
using WhaleDeck.Agent.Sites;
using WhaleDeck.Application.Models;
using WhaleDeck.Application.Sites;
using WhaleDeck.Contracts;
using WhaleDeck.Contracts.Agent.V1;
using WhaleDeck.Domain.Entities;

namespace WhaleDeck.Agent.Services;

internal sealed record WebsitePublicationCapabilityGrant(string Method, string BodySha256, long ExpiresAt)
{
    internal void Require(ServerCallContext context, IMessage request)
    {
        context.CancellationToken.ThrowIfCancellationRequested();
        if (context.Method != Method || DateTimeOffset.UtcNow.ToUnixTimeSeconds() > ExpiresAt ||
            WebsitePublicationBinding.Hash(request) != BodySha256) throw new RpcException(new(StatusCode.PermissionDenied, "WEBSITE_PUBLICATION_CAPABILITY_INVALID"));
    }
}

/// <summary>Resolves a runtime only after installed policy and local runtime checks succeed.</summary>
public interface IWebsitePublicationHostResolver
{
    WebsitePublicationRpcHost? CurrentHost { get; }
    [SupportedOSPlatform("linux")]
    WebsiteHttp01Host? Http01 => CurrentHost?.Challenges;
}

[SupportedOSPlatform("linux")]
public sealed partial class WebsitePublicationRpcHost : IWebsitePublicationHostResolver
{
    public WebsitePublicationRpcHost CurrentHost => this;
    internal WebsiteHttp01Host Challenges { get; }
    private readonly SiteRuntimeProvisioning _manager;
    private readonly StaticSiteRuntimePlan _allocation;
    private readonly SiteListener[] _protected;
    private readonly RegisteredWebsitePublicationGateway _registration;
    private readonly Func<CancellationToken, Task> _registrationGuard;
    private WebsitePublicationRpcHost(SiteRuntimeProvisioning manager, StaticSiteRuntimePlan allocation,
        SiteListener[] protectedListeners, RegisteredWebsitePublicationGateway registration, Func<CancellationToken, Task> registrationGuard)
    {
        _manager = manager; _allocation = allocation; _protected = protectedListeners; _registration = registration; _registrationGuard = registrationGuard;
        Challenges = new(registration.Policy, async (plan, ct) =>
        {
            await registrationGuard(ct);
            await registration.CheckHttp01Async(plan, ct);
            await registrationGuard(ct);
        }, registration.Http01Publisher, TimeProvider.System);
    }

    public static Task<WebsitePublicationRpcHost> OpenAsync(SiteRuntimeProvisioning manager, StaticSiteRuntimePlan allocation,
        IReadOnlyList<SiteListener> protectedListeners, CancellationToken token) =>
        OpenAsync(manager, allocation, protectedListeners, _ => Task.CompletedTask, token);

    public static async Task<WebsitePublicationRpcHost> OpenAsync(SiteRuntimeProvisioning manager, StaticSiteRuntimePlan allocation,
        IReadOnlyList<SiteListener> protectedListeners, Func<CancellationToken, Task> revalidateRegistration, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(manager); ArgumentNullException.ThrowIfNull(protectedListeners);
        ArgumentNullException.ThrowIfNull(revalidateRegistration); await revalidateRegistration(token);
        var reserved = protectedListeners.Take(129).ToArray();
        var registration = await manager.OpenRegisteredPublicationAsync(allocation, reserved, (_, _) =>
            throw new UnauthorizedAccessException("WEBSITE_PUBLICATION_REQUEST_CONTEXT_REQUIRED"), token);
        await revalidateRegistration(token);
        return new(manager, allocation, reserved, registration, revalidateRegistration);
    }

    public async Task<bool> IsReadyAsync(CancellationToken token)
    {
        try { await _registrationGuard(token); await _registration.CheckReadyAsync(token); await _registrationGuard(token); return true; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or System.Text.Json.JsonException) { return false; }
    }

    internal async Task<IReadOnlyList<WebsiteVisit>> ReadTrafficAsync(Guid siteId, string instance, string topology,
        CancellationToken token)
    {
        var policy = await ReadPolicyAsync(token);
        if (instance != policy.Runtime.InstanceId || topology != policy.Runtime.TopologySha256)
            throw new RpcException(new(StatusCode.FailedPrecondition, "WEBSITE_RUNTIME_CHANGED"));
        var sample = await _registration.ReadTrafficAsync(siteId, token);
        _ = await ReadPolicyAsync(token);
        return sample;
    }

    internal async Task<WebsitePublicationPolicy> ReadPolicyAsync(CancellationToken token)
    { await _registrationGuard(token); await _registration.CheckReadyAsync(token); await _registrationGuard(token); return _registration.Policy; }

    internal async Task<RegisteredWebsitePublicationGateway> OpenRequestAsync(WebsitePublicationCapabilityGrant grant,
        WebsitePublicationRequest request, ServerCallContext context, IMessage? boundBody = null)
    {
        await _registrationGuard(context.CancellationToken);
        return await _manager.OpenRegisteredPublicationAsync(_allocation, _protected, async (dispatch, ct) =>
        {
            ct.ThrowIfCancellationRequested(); await _registrationGuard(ct); grant.Require(context, boundBody ?? request);
            if (dispatch.OperationId.ToString("N") != request.OperationId || dispatch.ActorSubject != request.ActorSubject ||
                dispatch.LoginBinding != request.LoginBinding || dispatch.RequestSha256 != request.RequestSha256 || dispatch.LeaseToken.ToString("N") != request.LeaseToken)
                throw new UnauthorizedAccessException("WEBSITE_PUBLICATION_REQUEST_CONTEXT_CHANGED");
        }, context.CancellationToken);
    }
}

[SupportedOSPlatform("linux")]
public sealed partial class WebsitePublicationGrpcService(IWebsitePublicationHostResolver resolver, IConfiguration configuration) : WebsitePublicationService.WebsitePublicationServiceBase
{
    private WebsitePublicationRpcHost Host => resolver.CurrentHost ?? throw new RpcException(new(StatusCode.Unavailable, "WEBSITE_RUNTIME_NOT_READY"));
    private static readonly SemaphoreSlim ApplySlots = new(1, 1);
    private static readonly SemaphoreSlim ReadSlots = new(2, 2);
    public override Task<WebsitePublicationApplyReply> Apply(WebsitePublicationRequest request, ServerCallContext context) =>
        InSlot(ApplySlots, () => ApplyBound(request, context), context.CancellationToken);
    public override Task<WebsitePublicationInspectReply> Inspect(WebsitePublicationRequest request, ServerCallContext context) =>
        InSlot(ReadSlots, () => InspectBound(request, context), context.CancellationToken);
    public override Task<WebsitePublicationBindingReply> GetBinding(WebsitePublicationBindingQuery request, ServerCallContext context) =>
        InSlot(ReadSlots, () => ReadBinding(request, context), context.CancellationToken);

    private async Task<WebsitePublicationBindingReply> ReadBinding(WebsitePublicationBindingQuery request, ServerCallContext context)
    {
        var frozen = request.Clone(); var grant = Grant(frozen, context);
        if (!WebsitePublicationBinding.IsValid(frozen)) throw new RpcException(new(StatusCode.InvalidArgument, "WEBSITE_PUBLICATION_BINDING_QUERY_INVALID"));
        var host = Host;
        var policy = await host.ReadPolicyAsync(context.CancellationToken);
        grant.Require(context, frozen);
        if (!ReferenceEquals(host, Host))
            throw new RpcException(new(StatusCode.Unavailable, "WEBSITE_RUNTIME_CHANGED"));
        var result = new WebsitePublicationBindingReply { RequestBodySha256 = grant.BodySha256, HostResourceId = policy.Runtime.HostResourceId,
            ContentRootId = policy.Runtime.ContentRootId, RuntimeInstanceId = policy.Runtime.InstanceId, TopologySha256 = policy.Runtime.TopologySha256,
            SupportsTlsPublication = policy.SupportsTls, SupportsTraffic = true, SupportsHomepageCheck = true };
        result.Allocation.AddRange(policy.Runtime.Allocation.Select(listener => new WebsitePublicationListener { Address = listener.Address, Port = listener.Port }));
        result.ProtectedListeners.AddRange(policy.ProtectedListeners.Select(listener => new WebsitePublicationListener { Address = listener.Address, Port = listener.Port }));
        return result;
    }

    private async Task<WebsitePublicationApplyReply> ApplyBound(WebsitePublicationRequest request, ServerCallContext context)
    {
        var frozen = request.Clone(); var grant = RequireGrant(frozen, context);
        var endpoint = await Host.OpenRequestAsync(grant, frozen, context);
        var dispatch = Dispatch(frozen, endpoint.Policy);
        _ = await endpoint.BindRequestAsync(dispatch, grant.BodySha256, true, context.CancellationToken);
        var receipt = await endpoint.ApplyAsync(dispatch, context.CancellationToken);
        grant.Require(context, frozen);
        return new() { RequestBodySha256 = grant.BodySha256, Receipt = Receipt(receipt) };
    }

    private async Task<WebsitePublicationInspectReply> InspectBound(WebsitePublicationRequest request, ServerCallContext context)
    {
        var frozen = request.Clone(); var grant = RequireGrant(frozen, context);
        var endpoint = await Host.OpenRequestAsync(grant, frozen, context);
        var dispatch = Dispatch(frozen, endpoint.Policy);
        var bound = await endpoint.BindRequestAsync(dispatch, grant.BodySha256, false, context.CancellationToken);
        var observation = bound ? await endpoint.InspectAsync(dispatch, context.CancellationToken) :
            new WebsitePublicationRootObservation("Unregistered", false, "NotObserved", null);
        grant.Require(context, frozen);
        var result = new WebsitePublicationInspectReply { RequestBodySha256 = grant.BodySha256, State = observation.State,
            HasUnresolvedIntent = observation.HasUnresolvedIntent, RuntimeMatch = observation.RuntimeMatch };
        if (observation.Receipt is not null) result.Receipt = Receipt(observation.Receipt);
        return result;
    }

    private static WebsitePublicationCapabilityGrant RequireGrant(WebsitePublicationRequest request, ServerCallContext context)
    {
        if (!WebsitePublicationBinding.IsValid(request)) throw new RpcException(new(StatusCode.PermissionDenied, "WEBSITE_PUBLICATION_CAPABILITY_INVALID"));
        return Grant(request, context);
    }
    private static WebsitePublicationCapabilityGrant Grant(IMessage request, ServerCallContext context)
    {
        if (!context.UserState.TryGetValue(typeof(WebsitePublicationCapabilityGrant), out var value) ||
            value is not WebsitePublicationCapabilityGrant grant) throw new RpcException(new(StatusCode.PermissionDenied, "WEBSITE_PUBLICATION_CAPABILITY_INVALID"));
        grant.Require(context, request); return grant;
    }

    private static async Task<T> InSlot<T>(SemaphoreSlim slots, Func<Task<T>> action, CancellationToken token)
    {
        if (!await slots.WaitAsync(0, token)) throw new RpcException(new(StatusCode.ResourceExhausted, "WEBSITE_PUBLICATION_BUSY"));
        try { return await action(); }
        finally { slots.Release(); }
    }

    private static WebsitePublicationDispatch Dispatch(WebsitePublicationRequest request, WebsitePublicationPolicy policy)
    {
        var lease = Lease(request, policy);
        var row = lease.Intent;
        return WebsitePublicationDispatch.Create(new(row.ActorSubject, null, [], row.LoginBinding, row.TraceId, null), lease, policy);
    }

    private static WebsitePublicationLease Lease(WebsitePublicationRequest request, WebsitePublicationPolicy policy, DateTimeOffset? created = null)
    {
        var runtime = policy.Runtime;
        if (request.HostResourceId != runtime.HostResourceId || request.ContentRootId != runtime.ContentRootId ||
            request.RuntimeInstanceId != runtime.InstanceId || request.TopologySha256 != runtime.TopologySha256)
            throw new RpcException(new(StatusCode.FailedPrecondition, "WEBSITE_PUBLICATION_RUNTIME_CHANGED"));
        // The authenticated Worker attests committed metadata. Root independently rebuilds its command,
        // routing delta and generations against installed allocation, without trusting request-supplied paths.
        var row = new WebsitePublicationIntent
        {
            Id = Guid.ParseExact(request.OperationId, "N"), SiteId = Guid.ParseExact(request.SiteId, "N"),
            DraftRevisionId = Guid.ParseExact(request.DraftRevisionId, "N"), IdempotencyKey = Guid.ParseExact(request.IdempotencyKey, "N"),
            ActorSubject = request.ActorSubject, LoginBinding = request.LoginBinding, TraceId = "private-website-publication",
            Action = request.Action, RequestSha256 = request.RequestSha256, HostResourceId = request.HostResourceId,
            ContentRootId = request.ContentRootId, RuntimeInstanceId = request.RuntimeInstanceId, TopologySha256 = request.TopologySha256,
            ExpectedHostVersion = request.ExpectedHostVersion, ExpectedPublishedVersion = request.ExpectedPublishedVersion,
            PreviousGeneration = request.PreviousGeneration, TargetGeneration = request.TargetGeneration,
            AllocationJson = JsonSerializer.Serialize(runtime.Allocation, WebsitePublicationData.Json), BeforeJson = request.BeforeJson,
            BeforeSha256 = request.BeforeSha256, TargetJson = request.TargetJson, TargetSha256 = request.TargetSha256,
            State = "Executing", LeaseToken = Guid.ParseExact(request.LeaseToken, "N"), CreatedAtUtc = created ?? DateTimeOffset.UnixEpoch,
            RootStartedAtUtc = DateTimeOffset.UnixEpoch
        };
        return new(row, row.LeaseToken.Value, request.DraftVersion);
    }

    private static WebsitePublicationRpcReceipt Receipt(WebsitePublicationReceipt receipt) => new()
    {
        OperationId = receipt.OperationId.ToString("N"), RuntimeInstanceId = receipt.RuntimeInstanceId,
        PreviousGeneration = receipt.PreviousGeneration, TargetGeneration = receipt.TargetGeneration,
        TopologySha256 = receipt.TopologySha256, Outcome = receipt.Outcome
    };
}
