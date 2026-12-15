using System.Runtime.Versioning;
using Grpc.Core;
using WhaleDeck.Application.Sites;
using WhaleDeck.Contracts;
using WhaleDeck.Contracts.Agent.V1;

namespace WhaleDeck.Agent.Services;

[SupportedOSPlatform("linux")]
public sealed partial class WebsitePublicationRpcHost
{
    internal async Task<WebsiteHomepageObservation> CheckHomepageAsync(WebsiteHomepageQuery request, Action recheck,
        CancellationToken token)
    {
        var policy = await ReadPolicyAsync(token);
        var runtime = policy.Runtime;
        if (runtime.InstanceId != request.Scope.RuntimeInstanceId || runtime.TopologySha256 != request.Scope.TopologySha256)
            throw new RpcException(new(StatusCode.FailedPrecondition, "WEBSITE_RUNTIME_CHANGED"));
        var sites = WebsitePublicationData.Read(request.SitesJson, request.SitesSha256);
        var id = Guid.ParseExact(request.Scope.SiteId, "N");
        var site = sites.SingleOrDefault(item => item.Draft.SiteId == id)?.Draft ?? throw WebsitePublicationData.Invalid();
        var plan = WebsitePublicationData.ApprovalPlan(sites, runtime.Allocation, policy.ProtectedListeners);
        if (plan.Generation != request.Generation || sites.Any(item => item.Draft.ContentRootId != runtime.ContentRootId) ||
            site.Tls is not null && !policy.SupportsTls) throw WebsitePublicationData.Invalid();
        var result = await _registration.CheckHomepageAsync(plan, site, request.ListenerIndex, request.HostnameIndex, recheck, token);
        _ = await ReadPolicyAsync(token);
        return result;
    }
}

[SupportedOSPlatform("linux")]
public sealed partial class WebsitePublicationGrpcService
{
    public override Task<WebsiteHomepageReply> CheckHomepage(WebsiteHomepageQuery request, ServerCallContext context) =>
        InSlot(ReadSlots, async () =>
        {
            var frozen = request.Clone();
            var grant = Grant(frozen, context);
            if (!WebsiteHomepageBinding.IsValid(frozen))
                throw new RpcException(new(StatusCode.InvalidArgument, "WEBSITE_HOMEPAGE_INVALID"));
            var host = Host;
            void Recheck()
            {
                grant.Require(context, frozen);
                if (!ReferenceEquals(host, Host))
                    throw new RpcException(new(StatusCode.Unavailable, "WEBSITE_RUNTIME_CHANGED"));
            }
            var value = await host.CheckHomepageAsync(frozen, Recheck, context.CancellationToken);
            Recheck();
            return new WebsiteHomepageReply { RequestBodySha256 = grant.BodySha256, Result = value.Result,
                Status = value.Status ?? 0, ElapsedMs = value.ElapsedMs, Tls = value.Tls };
        }, context.CancellationToken);
}
