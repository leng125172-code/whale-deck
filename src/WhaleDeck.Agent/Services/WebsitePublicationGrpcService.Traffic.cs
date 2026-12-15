using System.Runtime.Versioning;
using Grpc.Core;
using WhaleDeck.Contracts;
using WhaleDeck.Contracts.Agent.V1;

namespace WhaleDeck.Agent.Services;

[SupportedOSPlatform("linux")]
public sealed partial class WebsitePublicationGrpcService
{
    public override Task<WebsiteTrafficReply> ReadTraffic(WebsiteTrafficQuery request, ServerCallContext context) =>
        InSlot(ReadSlots, async () =>
        {
            var frozen = request.Clone();
            var grant = Grant(frozen, context);
            if (!WebsiteTrafficBinding.IsValid(frozen))
                throw new RpcException(new(StatusCode.InvalidArgument, "WEBSITE_TRAFFIC_INVALID"));
            var host = Host;
            var visits = await host.ReadTrafficAsync(Guid.ParseExact(frozen.SiteId, "N"), frozen.RuntimeInstanceId,
                frozen.TopologySha256, context.CancellationToken);
            grant.Require(context, frozen);
            if (!ReferenceEquals(host, Host))
                throw new RpcException(new(StatusCode.Unavailable, "WEBSITE_RUNTIME_CHANGED"));
            var reply = new WebsiteTrafficReply { RequestBodySha256 = grant.BodySha256 };
            reply.Visits.AddRange(visits.Select(v => new WebsiteVisitRecord
            {
                UnixMs = v.AtUtc.ToUnixTimeMilliseconds(), Status = v.Status, BodyBytes = v.BodyBytes, DurationMs = v.DurationMs
            }));
            return reply;
        }, context.CancellationToken);
}
