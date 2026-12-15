using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Google.Protobuf.WellKnownTypes;
using Google.Protobuf;
using Grpc.Core;
using WhaleDeck.Application.Sites;
using WhaleDeck.Contracts;
using Rpc = WhaleDeck.Contracts.Agent.V1;

namespace WhaleDeck.Infrastructure.Agent;

public sealed partial class AgentGateway : IWebsitePublicationGateway, IWebsitePublicationPolicySource
{
    public async Task<WebsitePublicationPolicy> GetWebsitePublicationPolicyAsync(CancellationToken token)
    {
        // A single read obtains both flags. GetBinding rechecks the installed runtime independently.
        var stage = "Capabilities";
        var deadline = DateTime.UtcNow.AddSeconds(12);
        try
        {
            var caps = await _agent.GetCapabilitiesAsync(new Empty(), deadline: DateTime.UtcNow.AddSeconds(8),
                cancellationToken: token);
            stage = "CapabilityCheck";
            if (!WebsitePublicationBinding.IsSupported(caps))
                throw new RpcException(new(StatusCode.Unimplemented, "WEBSITE_PUBLICATION_CAPABILITY_UNAVAILABLE"));
            if (_capabilityKey is not { Length: >= 32 })
                throw new RpcException(new(StatusCode.PermissionDenied, "WEBSITE_PUBLICATION_CAPABILITY_UNAVAILABLE"));
            stage = "GetBinding";
            var request = new Rpc.WebsitePublicationBindingQuery { SchemaVersion = 1 };
            var client = new Rpc.WebsitePublicationService.WebsitePublicationServiceClient(_channel);
            var reply = await client.GetBindingAsync(request, WebsitePublicationHeaders(WebsitePublicationBinding.GetBinding, request),
                deadline: deadline, cancellationToken: token);
            stage = "BindingCheck";
            if (reply.CalculateSize() > WebsitePublicationBinding.MaximumReplyBytes ||
                reply.RequestBodySha256 != WebsitePublicationBinding.Hash(request) ||
                reply.Allocation.Count is < 1 or > 128 || reply.ProtectedListeners.Count > 128) throw WebsiteReceiptInvalid();
            if (reply.SupportsTlsPublication && !WebsiteTlsPublicationBinding.IsSupported(caps))
                throw new RpcException(new(StatusCode.Unimplemented, "WEBSITE_PUBLICATION_CAPABILITY_UNAVAILABLE"));
            var runtime = WebsiteRuntimeBinding.Create(reply.HostResourceId, reply.ContentRootId, reply.RuntimeInstanceId,
                reply.TopologySha256, reply.Allocation.Select(listener => new SiteListener(listener.Address, listener.Port)).ToArray());
            return new WebsitePublicationPolicy(runtime, reply.ProtectedListeners.Select(listener =>
                new SiteListener(listener.Address, listener.Port)).ToArray(), reply.SupportsTlsPublication,
                reply.SupportsTraffic && WebsiteTrafficBinding.IsSupported(caps),
                reply.SupportsHomepageCheck && WebsiteHomepageBinding.IsSupported(caps),
                WebsitePublicationBinding.SupportsTransferLimits(caps), WebsitePublicationBinding.SupportsHttpsRedirect(caps));
        }
        catch (RpcException failure)
        {
            failure.Data["WebsitePolicyStage"] = stage;
            throw;
        }
        catch (ArgumentException)
        {
            var failure = WebsiteReceiptInvalid();
            failure.Data["WebsitePolicyStage"] = stage;
            throw failure;
        }
    }

    public async Task<WebsitePublicationReceipt> ApplyAsync(WebsitePublicationDispatch dispatch, CancellationToken token)
    {
        var request = WebsitePublicationWire.Request(dispatch);
        var client = await WebsitePublicationClient(token, dispatch.RequiresTls, dispatch.RequiresTransferLimits, dispatch.RequiresHttpsRedirect);
        var reply = await client.ApplyAsync(request, WebsitePublicationHeaders(WebsitePublicationBinding.Apply, request),
            deadline: DateTime.UtcNow.AddSeconds(50), cancellationToken: token);
        if (reply.RequestBodySha256 != WebsitePublicationBinding.Hash(request) || reply.Receipt is null ||
            !WebsitePublicationBinding.Matches(request, reply.Receipt)) throw WebsiteReceiptInvalid();
        var receipt = WebsitePublicationWire.Receipt(reply.Receipt);
        dispatch.RequireReceipt(receipt); return receipt;
    }

    public async Task<WebsitePublicationRootObservation> InspectAsync(WebsitePublicationDispatch dispatch, CancellationToken token)
    {
        var request = WebsitePublicationWire.Request(dispatch);
        var client = await WebsitePublicationClient(token, dispatch.RequiresTls, dispatch.RequiresTransferLimits, dispatch.RequiresHttpsRedirect);
        var reply = await client.InspectAsync(request, WebsitePublicationHeaders(WebsitePublicationBinding.Inspect, request),
            deadline: DateTime.UtcNow.AddSeconds(30), cancellationToken: token);
        if (reply.RequestBodySha256 != WebsitePublicationBinding.Hash(request) ||
            reply.Receipt is not null && !WebsitePublicationBinding.Matches(request, reply.Receipt)) throw WebsiteReceiptInvalid();
        var receipt = reply.Receipt is null ? null : WebsitePublicationWire.Receipt(reply.Receipt);
        if (receipt is not null) dispatch.RequireReceipt(receipt);
        var valid = reply.State switch
        {
            "Unregistered" => !reply.HasUnresolvedIntent && receipt is null && reply.RuntimeMatch == "NotObserved",
            "Settled" => !reply.HasUnresolvedIntent && receipt is { Outcome: "Applied" or "Restored" } && reply.RuntimeMatch == "NotObserved",
            "Pending" => reply.HasUnresolvedIntent && receipt is null && reply.RuntimeMatch is "Target" or "Previous" or "Unknown",
            "PendingReceipt" => reply.HasUnresolvedIntent && receipt is { Outcome: "Applied" or "Restored" } && reply.RuntimeMatch is "Target" or "Previous" or "Unknown",
            _ => false
        };
        if (!valid) throw WebsiteReceiptInvalid();
        return new(reply.State, reply.HasUnresolvedIntent, reply.RuntimeMatch, receipt);
    }

    private async Task<Rpc.WebsitePublicationService.WebsitePublicationServiceClient> WebsitePublicationClient(CancellationToken token, bool requireTls = false, bool requireLimits = false, bool requireRedirect = false)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token); timeout.CancelAfter(TimeSpan.FromSeconds(5));
        var caps = await _agent.GetCapabilitiesAsync(new Empty(), cancellationToken: timeout.Token);
        if (!WebsitePublicationBinding.IsSupported(caps) || requireTls && !WebsiteTlsPublicationBinding.IsSupported(caps) ||
            requireRedirect && !WebsitePublicationBinding.SupportsHttpsRedirect(caps) ||
            requireLimits && !WebsitePublicationBinding.SupportsTransferLimits(caps)) throw new RpcException(new(StatusCode.Unimplemented, "WEBSITE_PUBLICATION_CAPABILITY_UNAVAILABLE"));
        if (_capabilityKey is not { Length: >= 32 }) throw new RpcException(new(StatusCode.PermissionDenied, "WEBSITE_PUBLICATION_CAPABILITY_UNAVAILABLE"));
        return new(_channel);
    }

    private Metadata WebsitePublicationHeaders(string method, IMessage request)
    {
        if (_capabilityKey is not { Length: >= 32 }) throw new RpcException(new(StatusCode.PermissionDenied, "WEBSITE_PUBLICATION_CAPABILITY_UNAVAILABLE"));
        var expires = DateTimeOffset.UtcNow.AddSeconds(55).ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        var nonce = Guid.NewGuid().ToString("N");
        var signature = Convert.ToHexString(HMACSHA256.HashData(_capabilityKey,
            Encoding.UTF8.GetBytes(WebsitePublicationBinding.Payload(expires, nonce, method, WebsitePublicationBinding.Hash(request)))));
        return new() { { "x-whaledeck-capability", expires + "." + nonce + "." + signature } };
    }
    private static RpcException WebsiteReceiptInvalid() => new(new Status(StatusCode.DataLoss, "WEBSITE_PUBLICATION_RECEIPT_INVALID"));
}

/// <summary>Copies immutable application facts before transport. It grants no permission.</summary>
public static partial class WebsitePublicationWire
{
    public static Rpc.WebsitePublicationRequest Request(WebsitePublicationDispatch dispatch)
    {
        ArgumentNullException.ThrowIfNull(dispatch);
        var request = new Rpc.WebsitePublicationRequest
        {
            SchemaVersion = 1, OperationId = dispatch.OperationId.ToString("N"), IdempotencyKey = dispatch.IdempotencyKey.ToString("N"),
            SiteId = dispatch.SiteId.ToString("N"), DraftRevisionId = dispatch.DraftRevisionId.ToString("N"), LeaseToken = dispatch.LeaseToken.ToString("N"),
            ActorSubject = dispatch.ActorSubject, LoginBinding = dispatch.LoginBinding, Action = dispatch.Action, DraftVersion = dispatch.DraftVersion,
            ExpectedPublishedVersion = dispatch.ExpectedPublishedVersion, ExpectedHostVersion = dispatch.ExpectedHostVersion,
            HostResourceId = dispatch.Runtime.HostResourceId, ContentRootId = dispatch.Runtime.ContentRootId,
            RuntimeInstanceId = dispatch.Runtime.InstanceId, TopologySha256 = dispatch.Runtime.TopologySha256,
            PreviousGeneration = dispatch.PreviousGeneration, TargetGeneration = dispatch.TargetGeneration, RequestSha256 = dispatch.RequestSha256,
            BeforeJson = dispatch.BeforeJson, BeforeSha256 = dispatch.BeforeSha256, TargetJson = dispatch.TargetJson, TargetSha256 = dispatch.TargetSha256
        };
        if (!WebsitePublicationBinding.IsValid(request)) throw WebsitePublicationData.Invalid();
        return request;
    }
    public static WebsitePublicationReceipt Receipt(Rpc.WebsitePublicationRpcReceipt receipt) => new(Guid.ParseExact(receipt.OperationId, "N"),
        receipt.RuntimeInstanceId, receipt.PreviousGeneration, receipt.TargetGeneration, receipt.TopologySha256, receipt.Outcome);
}
