using WhaleDeck.Application.Models;

namespace WhaleDeck.Application.Sites;

// Trusted application metadata only. Neither route manifests nor login bindings are returned by the BFF.
public sealed record WebsiteAcmeRoute(string Owner, string LoginBinding, WebsiteAcmeRequest Request,
    string RuntimeInstanceId, string Generation, string SitesJson)
{
    public override string ToString() => "ACME route [omitted]";
}

public interface IWebsiteHttp01Gateway
{
    Task RequireSupportAsync(CancellationToken token);
    Task<IAsyncDisposable> OpenAsync(WebsiteAcmeRoute route, WebsiteAcmeChallenge challenge, CancellationToken token);
}

public interface IWebsiteHttp01Lease : IAsyncDisposable
{
    Task RefreshAsync(CancellationToken token);
}

public sealed record WebsiteAcmeDirectory(string Authority, string? Terms);

public sealed class WebsiteAcmeIssuance(WebsiteAuthorization authorization, IWebsiteAcmeOrders orders,
    WebsitePublicationWorkerPolicy settings, IWebsitePublicationPolicySource policies, IWebsiteHttp01Gateway gateway,
    IWebsiteAcmeClient client)
{
    private Task Authorize(TerminalActor actor, CancellationToken token) => authorization.RequireAdministratorAsync(actor, token);

    private async Task<WebsitePublicationPolicy> Policy(TerminalActor actor, CancellationToken token)
    {
        await Authorize(actor, token);
        if (!settings.Enabled) throw new InvalidOperationException("WEBSITE_CENTER_DISABLED");
        await gateway.RequireSupportAsync(token);
        var policy = await policies.GetWebsitePublicationPolicyAsync(token);
        await Authorize(actor, token);
        return policy;
    }

    public async Task<WebsiteAcmeDirectory> DirectoryAsync(TerminalActor actor, CancellationToken token)
    {
        _ = await Policy(actor, token);
        var terms = await client.TermsAsync(token);
        await Authorize(actor, token);
        return new(client.DirectoryUrl.AbsoluteUri, terms);
    }

    public async Task<WebsiteAcmeOrderView> SubmitAsync(TerminalActor actor, WebsiteAcmeRequest request,
        bool confirmed, CancellationToken token)
    {
        if (!confirmed) throw new ArgumentException("WEBSITE_ACME_CONFIRMATION_REQUIRED");
        var spec = request.Normalize();
        var policy = await Policy(actor, token);
        var route = await orders.RouteAsync(actor, spec, policy, token);
        var status = await orders.SubmitAsync(actor, spec, ct => Recheck(actor, route, policy, ct), token);
        return View(status);
    }

    public async Task<WebsiteAcmeOrderView> ReviewAsync(TerminalActor actor, Guid id, bool confirmed, CancellationToken token)
    {
        if (!confirmed || id == Guid.Empty) throw new ArgumentException("WEBSITE_ACME_CONFIRMATION_REQUIRED");
        var policy = await Policy(actor, token);
        var status = await orders.ReadAsync(actor, id, ct => Authorize(actor, ct), token);
        if (status.State == "Submitting") throw new InvalidOperationException("WEBSITE_ACME_SUBMISSION_UNKNOWN");
        if (status.State != "ReceiptPending") return View(status);
        var route = await orders.RouteAsync(actor, status.Request, policy, token);
        return View(await orders.ReviewAsync(actor, status.Request, ct => Recheck(actor, route, policy, ct), token));
    }

    public async Task<WebsiteAcmeOrderView> CloseAsync(TerminalActor actor, Guid id, Guid certificateId, string expectedState,
        bool confirmed, CancellationToken token)
    {
        if (!confirmed || id == Guid.Empty || certificateId == Guid.Empty ||
            expectedState is not ("Submitting" or "ReceiptPending"))
            throw new ArgumentException("WEBSITE_ACME_CONFIRMATION_REQUIRED");
        await Authorize(actor, token);
        if (!settings.Enabled) throw new InvalidOperationException("WEBSITE_CENTER_DISABLED");
        // Closing is local. It must remain possible if the original publication no longer exists.
        return View(await orders.CloseAsync(actor, id, certificateId, expectedState, ct => Authorize(actor, ct), token));
    }

    public async Task<WebsiteAcmeOrderView> EnqueueAsync(TerminalActor actor, Guid id, bool confirmed, CancellationToken token)
    {
        if (!confirmed || id == Guid.Empty) throw new ArgumentException("WEBSITE_ACME_CONFIRMATION_REQUIRED");
        var policy = await Policy(actor, token);
        var status = await orders.ReadAsync(actor, id, ct => Authorize(actor, ct), token);
        if (status.State is "Issued" or "Stored" or "Queued" or "Verifying") return View(status);
        if (status.State is not ("Ordered" or "VerificationFailed"))
            throw new InvalidOperationException("WEBSITE_ACME_SUBMISSION_UNKNOWN");
        var route = await orders.RouteAsync(actor, status.Request, policy, token);
        return View(await orders.EnqueueAsync(actor, route, ct => Recheck(actor, route, policy, ct), token));
    }

    public async Task<bool> ProcessNextAsync(CancellationToken stopping)
    {
        if (!settings.Enabled) return false;
        var job = await orders.ClaimAsync(stopping);
        if (job is null) return false;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stopping);
            timeout.CancelAfter(TimeSpan.FromMinutes(11));
            var token = timeout.Token;
            var policy = await Policy(job.Actor, token);
            var route = await orders.RouteAsync(job.Actor, job.Request, policy, token);
            if (route.RuntimeInstanceId != job.RuntimeInstanceId || route.Generation != job.Generation)
                throw new InvalidOperationException("WEBSITE_ACME_CHANGED");
            Task Check(CancellationToken ct) => Recheck(job.Actor, route, policy, ct);
            using var material = await orders.CompleteAsync(job.Actor, job.Request,
                new Challenges(gateway, route, Check), Check, token, job.Lease);
            return true;
        }
        catch
        {
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await orders.FinishAttemptAsync(job, stopping.IsCancellationRequested, cleanup.Token);
            throw;
        }
    }

    public async Task<WebsiteAcmeOrderView> CompleteAsync(TerminalActor actor, Guid id, bool confirmed, CancellationToken token)
    {
        if (!confirmed || id == Guid.Empty) throw new ArgumentException("WEBSITE_ACME_CONFIRMATION_REQUIRED");
        var policy = await Policy(actor, token);
        var status = await orders.ReadAsync(actor, id, ct => Authorize(actor, ct), token);
        if (status.State is "Issued" or "Stored") return View(status);
        if (status.State is "Queued" or "Verifying") throw new InvalidOperationException("WEBSITE_ACME_CHANGED");
        if (status.State is not ("Ordered" or "VerificationFailed")) throw new InvalidOperationException("WEBSITE_ACME_SUBMISSION_UNKNOWN");
        var route = await orders.RouteAsync(actor, status.Request, policy, token);
        Task Check(CancellationToken ct) => Recheck(actor, route, policy, ct);
        using var result = await orders.CompleteAsync(actor, status.Request, new Challenges(gateway, route, Check), Check, token);
        return View(await orders.ReadAsync(actor, id, ct => Authorize(actor, ct), token));
    }

    private async Task Recheck(TerminalActor actor, WebsiteAcmeRoute route, WebsitePublicationPolicy policy, CancellationToken token)
    {
        await Authorize(actor, token);
        await orders.RequireRouteAsync(route, policy, token);
        await Authorize(actor, token);
    }

    internal sealed class Challenges(IWebsiteHttp01Gateway gateway, WebsiteAcmeRoute route,
        Func<CancellationToken, Task> check) : IWebsiteAcmeChallenges
    {
        public async Task<IAsyncDisposable> PublishAsync(WebsiteAcmeChallenge challenge, CancellationToken token)
        {
            await check(token);
            var result = await gateway.OpenAsync(route, challenge, token);
            try { await check(token); return result; }
            catch { await result.DisposeAsync(); throw; }
        }
    }

    private static WebsiteAcmeOrderView View(WebsiteAcmeStatus status)
    {
        var spec = status.Request;
        return new(spec.Id, spec.SiteId, spec.CertificateId, spec.PublishedVersion, spec.ExpectedCertificateVersion,
            spec.Domains, status.State, status.UpdatedAtUtc);
    }
}
