using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using WhaleDeck.Application.Sites;
using WhaleDeck.Contracts;
using Rpc = WhaleDeck.Contracts.Agent.V1;

namespace WhaleDeck.Infrastructure.Agent;

public sealed partial class AgentGateway : IWebsiteHttp01Gateway
{
    public async Task RequireSupportAsync(CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        var caps = await _agent.GetCapabilitiesAsync(new Empty(), cancellationToken: timeout.Token);
        if (!WebsiteHttp01Binding.IsSupported(caps) || _capabilityKey is not { Length: >= 32 })
            throw new RpcException(new(StatusCode.Unimplemented, "WEBSITE_ACME_UNAVAILABLE"));
    }

    public async Task<IAsyncDisposable> OpenAsync(WebsiteAcmeRoute route, WebsiteAcmeChallenge challenge, CancellationToken token)
    {
        await RequireSupportAsync(token);
        var spec = route.Request.Normalize();
        if (!spec.Domains.Contains(challenge.Hostname, StringComparer.Ordinal)) throw WebsitePublicationData.Invalid();
        var request = new Rpc.WebsiteHttp01Request
        {
            SchemaVersion = 1, Action = "Open", LeaseId = Guid.NewGuid().ToString("N"),
            Start = new()
            {
                ActorSubject = route.Owner, LoginBinding = route.LoginBinding, OrderId = spec.Id.ToString("N"),
                SiteId = spec.SiteId.ToString("N"), PublishedVersion = spec.PublishedVersion,
                RuntimeInstanceId = route.RuntimeInstanceId, Generation = route.Generation,
                SitesJson = route.SitesJson, SitesSha256 = WebsiteDraftWrite.Hash(route.SitesJson),
                Hostname = challenge.Hostname, Token = challenge.Token, KeyAuthorization = challenge.KeyAuthorization
            }
        };
        if (!WebsiteHttp01Binding.IsValid(request)) throw WebsitePublicationData.Invalid();
        var lease = new Http01Lease(this, request.LeaseId, WebsitePublicationBinding.Hash(request));
        try { await SendHttp01Async(request, token); return lease; }
        catch
        {
            try { await lease.DisposeAsync(); }
            catch (Exception error) when (error is RpcException or OperationCanceledException) { /* Grant expires independently. */ }
            throw;
        }
    }

    private async Task SendHttp01Async(Rpc.WebsiteHttp01Request request, CancellationToken token)
    {
        var client = new Rpc.WebsitePublicationService.WebsitePublicationServiceClient(_channel);
        var reply = await client.Http01Async(request, WebsitePublicationHeaders(WebsiteHttp01Binding.Method, request),
            deadline: DateTime.UtcNow.AddSeconds(12), cancellationToken: token);
        if (reply.RequestBodySha256 != WebsitePublicationBinding.Hash(request) || reply.LeaseId != request.LeaseId ||
            reply.State != (request.Action == "Close" ? "Closed" : "Active") ||
            reply.CalculateSize() > WebsitePublicationBinding.MaximumReplyBytes) throw WebsiteReceiptInvalid();
    }

    private sealed class Http01Lease(AgentGateway owner, string id, string hash) : IWebsiteHttp01Lease
    {
        private int disposed;
        private Rpc.WebsiteHttp01Request Command(string action) => new()
            { SchemaVersion = 1, Action = action, LeaseId = id, OpenSha256 = hash };

        public Task RefreshAsync(CancellationToken token)
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref disposed) != 0, this);
            return owner.SendHttp01Async(Command("Refresh"), token);
        }

        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0) return;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await owner.SendHttp01Async(Command("Close"), timeout.Token);
        }
    }
}
