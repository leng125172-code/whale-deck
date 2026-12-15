using WhaleDeck.Application.Models;

namespace WhaleDeck.Application.Sites;

public sealed record WebsiteTrafficScope(Guid SiteId, string InstanceId, string Topology, long PublishedVersion, long HostVersion, string Generation);
public sealed record WebsiteVisit(DateTimeOffset AtUtc, int Status, long BodyBytes, int DurationMs);
public sealed record WebsiteTrafficReport(Guid SiteId, long PublishedVersion, DateTimeOffset CheckedAtUtc, int Hours,
    int? StatusClass, int? Status, int ContainerLineLimit, int Requests, long BodyBytes, int ClientErrors, int ServerErrors,
    decimal? AverageMs, IReadOnlyList<WebsiteVisit> Recent);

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

    public async Task<WebsiteTrafficReport> ReadAsync(TerminalActor actor, Guid id, int hours, int? statusClass,
        int? status, CancellationToken token)
    {
        if (id == Guid.Empty || hours is not (1 or 6 or 24) || statusClass is < 1 or > 5 ||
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
        return Summarize(scope, sample, hours, statusClass, status, clock.GetUtcNow());
    }

    internal static WebsiteTrafficReport Summarize(WebsiteTrafficScope scope, IReadOnlyList<WebsiteVisit> sample, int hours,
        int? statusClass, int? status, DateTimeOffset now)
    {
        if (sample.Count > LineLimit || sample.Any(v => v.Status is < 100 or > 599 || v.DurationMs < 0 ||
            v.BodyBytes is < 0 or > MaximumBodyBytes || v.AtUtc.Offset != TimeSpan.Zero))
            throw new InvalidOperationException("WEBSITE_TRAFFIC_INVALID");
        var start = now.AddHours(-hours);
        var hits = sample.Where(v => v.AtUtc >= start && v.AtUtc <= now &&
            (status is null || v.Status == status) && (statusClass is null || v.Status / 100 == statusClass)).OrderByDescending(v => v.AtUtc).ToArray();
        return new(scope.SiteId, scope.PublishedVersion, now, hours, statusClass, status, LineLimit, hits.Length,
            hits.Sum(v => v.BodyBytes), hits.Count(v => v.Status / 100 == 4), hits.Count(v => v.Status / 100 == 5),
            hits.Length == 0 ? null : Math.Round(hits.Average(v => (decimal)v.DurationMs), 1),
            hits.Take(DetailLimit).ToArray());
    }
}
