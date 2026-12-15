using WhaleDeck.Application.Models;

namespace WhaleDeck.Application.Sites;

public sealed record WebsiteTrafficScope(Guid SiteId, string InstanceId, string Topology, long PublishedVersion, long HostVersion, string Generation);
public sealed record WebsiteVisit(DateTimeOffset AtUtc, int Status, long BodyBytes, int DurationMs);
public sealed record WebsiteTrafficSearch(int Hours = 24, int? StatusClass = null, int? Status = null,
    int MinDurationMs = 0, long MinBodyBytes = 0, string Order = "recent");
public sealed record WebsiteTrafficReport(Guid SiteId, long PublishedVersion, DateTimeOffset CheckedAtUtc, int Hours,
    int? StatusClass, int? Status, int ContainerLineLimit, int Requests, long BodyBytes, int ClientErrors, int ServerErrors,
    decimal? AverageMs, int? P95Ms, int MinDurationMs, long MinBodyBytes, string Order, IReadOnlyList<WebsiteVisit> Recent);

public interface IWebsiteTrafficReader
{
    Task<WebsiteTrafficScope?> FindAsync(string owner, Guid siteId, CancellationToken token);
}

public interface IWebsiteTrafficGateway
{
    Task<IReadOnlyList<WebsiteVisit>> ReadAsync(TerminalActor actor, WebsiteTrafficScope scope, CancellationToken token);
}

public sealed class WebsiteTraffic(WebsiteAuthorization authorization, IWebsiteTrafficReader reader,
    IWebsiteTrafficGateway gateway, WebsitePublicationWorkerPolicy settings, TimeProvider clock)
{
    public const int LineLimit = 256;
    public const int DetailLimit = 50;
    // Even a full sample must sum to an exact integer in the browser.
    public const long MaximumBodyBytes = 9_007_199_254_740_991L / LineLimit;

    public async Task<WebsiteTrafficReport> ReadAsync(TerminalActor actor, Guid id, WebsiteTrafficSearch search,
        CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(search);
        var (hours, statusClass, status, minDurationMs, minBodyBytes, order) = search;
        if (minDurationMs < 0 || minBodyBytes is < 0 or > MaximumBodyBytes ||
            order is not ("recent" or "slowest" or "largest") || id == Guid.Empty || hours is not (1 or 6 or 24) || statusClass is < 1 or > 5 ||
            status is < 100 or > 599 || status.HasValue && statusClass.HasValue)
            throw new ArgumentException("WEBSITE_TRAFFIC_INVALID");
        await authorization.RequireAdministratorAsync(actor, token);
        if (!settings.Enabled) throw new InvalidOperationException("WEBSITE_CENTER_DISABLED");
        var scope = await reader.FindAsync(actor.Subject, id, token) ?? throw new KeyNotFoundException("WEBSITE_NOT_FOUND");
        if (scope.SiteId != id || scope.PublishedVersion < 1) throw new InvalidOperationException("WEBSITE_PUBLICATION_CHANGED");
        await authorization.RequireAdministratorAsync(actor, token);
        var sample = await gateway.ReadAsync(actor, scope, token);
        if (await reader.FindAsync(actor.Subject, id, token) != scope)
            throw new InvalidOperationException("WEBSITE_PUBLICATION_CHANGED");
        await authorization.RequireAdministratorAsync(actor, token);
        return Summarize(scope, sample, search, clock.GetUtcNow());
    }

    private static WebsiteTrafficReport Summarize(WebsiteTrafficScope scope, IReadOnlyList<WebsiteVisit> sample,
        WebsiteTrafficSearch search, DateTimeOffset now)
    {
        if (sample.Count > LineLimit || sample.Any(v => v.Status is < 100 or > 599 || v.DurationMs < 0 ||
            v.BodyBytes is < 0 or > MaximumBodyBytes || v.AtUtc.Offset != TimeSpan.Zero))
            throw new InvalidOperationException("WEBSITE_TRAFFIC_INVALID");
        var (hours, statusClass, status, minDurationMs, minBodyBytes, order) = search;
        var start = now.AddHours(-hours);
        var hits = sample.Where(v => v.AtUtc >= start && v.AtUtc <= now &&
            v.DurationMs >= minDurationMs && v.BodyBytes >= minBodyBytes &&
            (status is null || v.Status == status) && (statusClass is null || v.Status / 100 == statusClass)).ToArray();
        var details = order switch
        {
            "slowest" => hits.OrderByDescending(v => v.DurationMs).ThenByDescending(v => v.AtUtc),
            "largest" => hits.OrderByDescending(v => v.BodyBytes).ThenByDescending(v => v.AtUtc),
            _ => hits.OrderByDescending(v => v.AtUtc)
        };
        // Nearest rank over all matches, before capping the detail page.
        var durations = hits.Select(v => v.DurationMs).Order().ToArray();
        int? p95 = durations.Length == 0 ? null : durations[(95 * durations.Length - 1) / 100];
        return new(scope.SiteId, scope.PublishedVersion, now, hours, statusClass, status, LineLimit, hits.Length,
            hits.Sum(v => v.BodyBytes), hits.Count(v => v.Status / 100 == 4), hits.Count(v => v.Status / 100 == 5),
            hits.Length == 0 ? null : Math.Round(hits.Average(v => (decimal)v.DurationMs), 1),
            p95, minDurationMs, minBodyBytes, order, details.Take(DetailLimit).ToArray());
    }
}
