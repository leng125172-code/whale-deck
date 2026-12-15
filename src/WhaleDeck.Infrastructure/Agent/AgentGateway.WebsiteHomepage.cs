using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using WhaleDeck.Application.Models;
using WhaleDeck.Application.Sites;
using WhaleDeck.Contracts;
using Rpc = WhaleDeck.Contracts.Agent.V1;

namespace WhaleDeck.Infrastructure.Agent;

public sealed partial class AgentGateway : IWebsiteHomepageGateway
{
    public async Task<WebsiteHomepageObservation> CheckAsync(TerminalActor actor, WebsiteTrafficScope scope,
        string sitesJson, int listenerIndex, int hostnameIndex, CancellationToken token)
    {
        var request = new Rpc.WebsiteHomepageQuery
        {
            Scope = new()
            {
                SchemaVersion = 1, ActorSubject = actor.Subject, LoginBinding = actor.LoginBinding,
                SiteId = scope.SiteId.ToString("N"), RuntimeInstanceId = scope.InstanceId, TopologySha256 = scope.Topology
            },
            PublishedVersion = scope.PublishedVersion, Generation = scope.Generation,
            ListenerIndex = listenerIndex, HostnameIndex = hostnameIndex,
            SitesJson = sitesJson, SitesSha256 = WebsiteDraftWrite.Hash(sitesJson)
        };
        if (!WebsiteHomepageBinding.IsValid(request)) throw WebsiteReceiptInvalid();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        var caps = await _agent.GetCapabilitiesAsync(new Empty(), cancellationToken: timeout.Token);
        if (!WebsiteHomepageBinding.IsSupported(caps))
            throw new RpcException(new(StatusCode.Unimplemented, "WEBSITE_HOMEPAGE_UNAVAILABLE"));
        var client = new Rpc.WebsitePublicationService.WebsitePublicationServiceClient(_channel);
        var reply = await client.CheckHomepageAsync(request, WebsitePublicationHeaders(WebsiteHomepageBinding.Method, request),
            deadline: DateTime.UtcNow.AddSeconds(15), cancellationToken: token);
        if (reply.CalculateSize() > 256 || reply.RequestBodySha256 != WebsitePublicationBinding.Hash(request))
            throw WebsiteReceiptInvalid();
        return new(reply.Result, reply.Status == 0 ? null : reply.Status, reply.ElapsedMs, reply.Tls);
    }
}
