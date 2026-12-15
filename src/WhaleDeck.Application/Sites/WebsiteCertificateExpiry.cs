using WhaleDeck.Application.Models;

namespace WhaleDeck.Application.Sites;

public sealed record WebsiteExpirySite(Guid SiteId, string DisplayName);
public sealed record WebsiteExpiryItem(Guid CertificateId, long Version, string DisplayName, DateTimeOffset NotAfterUtc,
    bool IsCurrent, string Stage, IReadOnlyList<WebsiteExpirySite> PublishedSites);
public sealed record WebsiteExpiryReport(DateTimeOffset CheckedAtUtc, IReadOnlyList<WebsiteExpiryItem> Items);

public interface IWebsiteExpiryReader
{
    Task<WebsiteExpiryReport> ReadAsync(string subject, DateTimeOffset now, CancellationToken token);
}

public sealed class WebsiteCertificateExpiry(WebsiteAuthorization authorization, IWebsiteExpiryReader reader, TimeProvider clock)
{
    public async Task<WebsiteExpiryReport> ReadAsync(TerminalActor actor, CancellationToken token)
    {
        await authorization.RequireAdministratorAsync(actor, token);
        var result = await reader.ReadAsync(actor.Subject, clock.GetUtcNow(), token);
        await authorization.RequireAdministratorAsync(actor, token);
        token.ThrowIfCancellationRequested();
        return result;
    }

    public static string? Stage(DateTimeOffset notAfter, DateTimeOffset now)
    {
        var left = notAfter - now;
        if (left <= TimeSpan.Zero) return "Expired";
        if (left <= TimeSpan.FromDays(1)) return "Day";
        if (left <= TimeSpan.FromDays(7)) return "Week";
        return left <= TimeSpan.FromDays(30) ? "Month" : null;
    }
}
