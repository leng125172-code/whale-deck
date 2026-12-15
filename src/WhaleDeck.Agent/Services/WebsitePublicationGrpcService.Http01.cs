using System.Runtime.Versioning;
using Grpc.Core;
using WhaleDeck.Application.Sites;
using WhaleDeck.Contracts;
using WhaleDeck.Contracts.Agent.V1;

namespace WhaleDeck.Agent.Services;

[SupportedOSPlatform("linux")]
public sealed partial class WebsitePublicationGrpcService
{
    public override Task<WebsiteHttp01Reply> Http01(WebsiteHttp01Request request, ServerCallContext context)
    {
        var frozen = request.Clone();
        if (!WebsiteHttp01Binding.IsValid(frozen)) throw new RpcException(new(StatusCode.InvalidArgument, "WEBSITE_ACME_INVALID"));
        var grant = Grant(frozen, context);
        var host = resolver.Http01 ?? throw new RpcException(new(StatusCode.Unavailable, "WEBSITE_RUNTIME_NOT_READY"));
        return host.HandleAsync(frozen, grant.BodySha256, grant.ExpiresAt, () =>
        {
            grant.Require(context, frozen);
            if (!ReferenceEquals(host, resolver.Http01)) throw new InvalidOperationException("WEBSITE_PUBLICATION_RUNTIME_CHANGED");
        }, context.CancellationToken);
    }
}

/// <summary>One responder per registered runtime. The client must renew the short grant while the CA is validating.</summary>
[SupportedOSPlatform("linux")]
public sealed class WebsiteHttp01Host(WebsitePublicationPolicy policy,
    Func<StaticSiteRuntimePlan, CancellationToken, Task> verify,
    Func<StaticSiteRuntimePlan, Guid, Func<CancellationToken, Task>, IWebsiteAcmeChallenges> publisher,
    TimeProvider clock)
{
    private static readonly SemaphoreSlim Changes = new(1, 1);
    private sealed record Lease(string Id, string Hash, StaticSiteRuntimePlan Plan, DateTimeOffset Limit,
        CancellationTokenSource Lifetime, IAsyncDisposable Listener);
    private Lease? active;

    internal async Task<WebsiteHttp01Reply> HandleAsync(WebsiteHttp01Request request, string hash, long expires,
        Action recheck, CancellationToken token)
    {
        await Changes.WaitAsync(token);
        try
        {
            recheck();
            if (active is { } expired && expired.Lifetime.IsCancellationRequested) await Release(expired);
            if (request.Action == "Open")
            {
                if (active is not null) throw new InvalidOperationException("WEBSITE_ACME_BUSY");
                await Open(request, hash, expires, recheck, token);
            }
            else if (active is { } current && current.Id == request.LeaseId && current.Hash == request.OpenSha256)
            {
                if (request.Action == "Close") await Release(current);
                else
                {
                    try
                    {
                        await verify(current.Plan, token);
                        recheck();
                        current.Lifetime.Token.ThrowIfCancellationRequested();
                        current.Lifetime.CancelAfter(Duration(expires, current.Limit));
                    }
                    catch { await Release(current); throw; }
                }
            }
            else if (request.Action != "Close" || active is not null)
                throw new InvalidOperationException("WEBSITE_ACME_LEASE_CHANGED");
            return new() { RequestBodySha256 = hash, LeaseId = request.LeaseId, State = request.Action == "Close" ? "Closed" : "Active" };
        }
        finally { Changes.Release(); }
    }

    private async Task Open(WebsiteHttp01Request request, string hash, long expires, Action recheck, CancellationToken token)
    {
        var start = request.Start;
        var runtime = policy.Runtime;
        if (!policy.SupportsTls || start.RuntimeInstanceId != runtime.InstanceId)
            throw new InvalidOperationException("WEBSITE_PUBLICATION_RUNTIME_CHANGED");
        var sites = WebsitePublicationData.Read(start.SitesJson, start.SitesSha256);
        var siteId = Guid.ParseExact(start.SiteId, "N");
        var plan = WebsitePublicationData.ApprovalPlan(sites, runtime.Allocation, policy.ProtectedListeners);
        if (start.Generation != plan.Generation || sites.Any(site => site.Draft.ContentRootId != runtime.ContentRootId))
            throw WebsitePublicationData.Invalid();
        var challenge = new WebsiteAcmeChallenge(start.Hostname, start.Token, start.KeyAuthorization);
        WebsiteHttp01.RequireRoute(plan, siteId, challenge);
        async Task Check(CancellationToken lifetime)
        {
            recheck();
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(lifetime, token);
            await verify(plan, linked.Token);
            recheck();
        }
        var limit = clock.GetUtcNow().AddMinutes(10);
        var source = new CancellationTokenSource(Duration(expires, limit), clock);
        IAsyncDisposable? listener = null;
        try
        {
            listener = await publisher(plan, siteId, Check).PublishAsync(challenge, source.Token);
            recheck();
            source.Token.ThrowIfCancellationRequested();
            active = new(request.LeaseId, hash, plan, limit, source, listener);
            _ = ExpireAsync(active);
        }
        catch
        {
            try { if (listener is not null) await listener.DisposeAsync(); }
            finally { source.Dispose(); }
            throw;
        }
    }

    private TimeSpan Duration(long grantExpires, DateTimeOffset limit)
    {
        var now = clock.GetUtcNow();
        var duration = new[] { TimeSpan.FromSeconds(40), DateTimeOffset.FromUnixTimeSeconds(grantExpires) - now, limit - now }.Min();
        return duration > TimeSpan.Zero ? duration : throw new InvalidOperationException("WEBSITE_ACME_LEASE_EXPIRED");
    }

    private async Task ExpireAsync(Lease lease)
    {
        try { await Task.Delay(Timeout.InfiniteTimeSpan, lease.Lifetime.Token); }
        catch (OperationCanceledException) { }
        await Changes.WaitAsync();
        try { if (ReferenceEquals(active, lease)) await Release(lease); }
        finally { Changes.Release(); }
    }

    private async Task Release(Lease lease)
    {
        active = null;
        try
        {
            await lease.Lifetime.CancelAsync();
            await lease.Listener.DisposeAsync();
        }
        finally { lease.Lifetime.Dispose(); }
    }
}
