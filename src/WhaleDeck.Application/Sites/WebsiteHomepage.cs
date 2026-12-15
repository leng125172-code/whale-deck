using WhaleDeck.Application.Models;

namespace WhaleDeck.Application.Sites;

public interface IWebsiteHomepageSource
{
    Task<WebsitePublicationSite[]> PublishedAsync(CancellationToken token);
}

public interface IWebsiteHomepageGateway
{
    Task<WebsiteHomepageObservation> CheckAsync(TerminalActor actor, WebsiteTrafficScope scope,
        string sitesJson, int listenerIndex, int hostnameIndex, CancellationToken token);
}

public sealed record WebsiteHomepageObservation(string Result, int? Status, int ElapsedMs, bool Tls);
public sealed record WebsiteHomepageReport(Guid SiteId, long PublishedVersion, int ListenerIndex, int HostnameIndex,
    DateTimeOffset CheckedAtUtc, WebsiteHomepageObservation Observation);

public sealed class WebsiteHomepage(WebsiteAuthorization authorization, IWebsiteTrafficReader reader,
    IWebsiteHomepageSource source, IWebsiteHomepageGateway gateway, WebsitePublicationWorkerPolicy settings, TimeProvider clock)
{
    public async Task<WebsiteHomepageReport> CheckAsync(TerminalActor actor, Guid id, long publishedVersion,
        int listenerIndex, int hostnameIndex, CancellationToken token)
    {
        if (id == Guid.Empty || publishedVersion is < 1 or long.MaxValue || listenerIndex is < 0 or >= 16 ||
            hostnameIndex is < 0 or >= 32) throw new ArgumentException("WEBSITE_HOMEPAGE_INVALID");
        await authorization.RequireAdministratorAsync(actor, token);
        if (!settings.Enabled) throw new InvalidOperationException("WEBSITE_CENTER_DISABLED");
        var scope = await reader.FindAsync(actor.Subject, id, token) ?? throw new KeyNotFoundException("WEBSITE_NOT_FOUND");
        if (scope.SiteId != id || scope.PublishedVersion != publishedVersion) throw Changed();
        return await ObserveAsync(actor, scope, listenerIndex, hostnameIndex,
            ct => authorization.RequireAdministratorAsync(actor, ct), token);
    }

    internal async Task<(string Json, bool Tls)> TargetAsync(Guid id, int listenerIndex, int hostnameIndex, CancellationToken token)
    {
        var sites = await source.PublishedAsync(token);
        var site = sites.SingleOrDefault(s => s.Draft.SiteId == id)?.Draft ?? throw Changed();
        if (listenerIndex >= site.Routing.Listeners.Count || hostnameIndex >= Math.Max(1, site.Routing.Hostnames.Count))
            throw new ArgumentException("WEBSITE_HOMEPAGE_INVALID");
        var tls = site.Tls?.Listeners.Contains(site.Routing.Listeners[listenerIndex]) == true;
        return (WebsitePublicationData.Serialize(sites), tls);
    }

    internal async Task<WebsiteHomepageReport> ObserveAsync(TerminalActor actor, WebsiteTrafficScope scope,
        int listenerIndex, int hostnameIndex, Func<CancellationToken, Task> authorize, CancellationToken token)
    {
        var id = scope.SiteId;
        var (json, tls) = await TargetAsync(id, listenerIndex, hostnameIndex, token);
        async Task Recheck()
        {
            if (await reader.FindAsync(actor.Subject, id, token) != scope) throw Changed();
            await authorize(token);
            token.ThrowIfCancellationRequested();
        }
        await Recheck();
        var value = await gateway.CheckAsync(actor, scope, json, listenerIndex, hostnameIndex, token);
        await Recheck();
        if (value.Tls != tls || value.ElapsedMs is < 0 or > 15000 || value.Result switch
            {
                "Response" => value.Status is not (>= 200 and <= 599),
                "Timeout" or "ConnectionFailed" or "GenerationMismatch" => value.Status is not null,
                "TlsFailed" => !tls || value.Status is not null,
                _ => true
            }) throw new InvalidOperationException("WEBSITE_HOMEPAGE_INDETERMINATE");
        return new(id, scope.PublishedVersion, listenerIndex, hostnameIndex, clock.GetUtcNow(), value);
    }

    private static InvalidOperationException Changed() => new("WEBSITE_PUBLICATION_CHANGED");
}
