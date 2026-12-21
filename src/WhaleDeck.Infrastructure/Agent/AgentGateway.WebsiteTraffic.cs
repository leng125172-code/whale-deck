using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using WhaleDeck.Application.Models;
using WhaleDeck.Application.Sites;
using WhaleDeck.Contracts;
using Rpc = WhaleDeck.Contracts.Agent.V1;

namespace WhaleDeck.Infrastructure.Agent;

public sealed partial class AgentGateway : IWebsiteTrafficGateway
{
    internal static DateTime TrafficReadDeadline(DateTime started, DateTime ready)
    {
        var deadline = started.AddSeconds(20);
        var readDeadline = ready.AddSeconds(15);
        return readDeadline < deadline ? readDeadline : deadline;
    }

    public async Task<IReadOnlyList<WebsiteVisit>> ReadAsync(TerminalActor actor, WebsiteTrafficScope scope,
        CancellationToken token)
    {
        var request = new Rpc.WebsiteTrafficQuery
        {
            SchemaVersion = 1, ActorSubject = actor.Subject, LoginBinding = actor.LoginBinding,
            SiteId = scope.SiteId.ToString("N"), RuntimeInstanceId = scope.InstanceId, TopologySha256 = scope.Topology
        };
        if (!WebsiteTrafficBinding.IsValid(request)) throw WebsiteReceiptInvalid();
        // Runtime readiness may inspect Docker. Share the original 5 + 15 second budget.
        var started = DateTime.UtcNow;
        var stage = "Capabilities";
        try
        {
            var caps = await _agent.GetCapabilitiesAsync(new Empty(), deadline: started.AddSeconds(8),
                cancellationToken: token);
            stage = "CapabilityCheck";
            if (!WebsiteTrafficBinding.IsSupported(caps))
                throw new RpcException(new(StatusCode.Unimplemented, "WEBSITE_TRAFFIC_UNAVAILABLE"));
            stage = "ReadTraffic";
            var client = new Rpc.WebsitePublicationService.WebsitePublicationServiceClient(_channel);
            var reply = await client.ReadTrafficAsync(request, WebsitePublicationHeaders(WebsiteTrafficBinding.Method, request),
                deadline: TrafficReadDeadline(started, DateTime.UtcNow), cancellationToken: token);
            stage = "TrafficReceipt";
            if (reply.CalculateSize() > WebsitePublicationBinding.MaximumReplyBytes ||
                reply.RequestBodySha256 != WebsitePublicationBinding.Hash(request) || reply.Visits.Count > WebsiteTraffic.LineLimit ||
                reply.Visits.Any(v => v.UnixMs is < 0 or > 253402300799999 || v.Status is < 100 or > 599 ||
                    v.BodyBytes is < 0 or > WebsiteTraffic.MaximumBodyBytes || v.DurationMs < 0)) throw WebsiteReceiptInvalid();
            return reply.Visits.Select(v => new WebsiteVisit(DateTimeOffset.FromUnixTimeMilliseconds(v.UnixMs),
                v.Status, v.BodyBytes, v.DurationMs)).ToArray();
        }
        catch (RpcException failure)
        {
            failure.Data["WebsitePolicyStage"] = stage;
            throw;
        }
    }
}
