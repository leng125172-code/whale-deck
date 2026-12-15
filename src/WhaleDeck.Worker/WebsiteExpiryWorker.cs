using Microsoft.EntityFrameworkCore;
using WhaleDeck.Application.Sites;
using WhaleDeck.Domain.Entities;
using WhaleDeck.Infrastructure.Persistence;

namespace WhaleDeck.Worker;

public sealed partial class WebsiteExpiryWorker(IServiceScopeFactory scopes, TimeProvider clock,
    ILogger<WebsiteExpiryWorker> logger) : BackgroundService
{
    public async Task<int> CheckOnceAsync(CancellationToken token)
    {
        var count = 0;
        var failed = false;
        var after = "";
        while (true)
        {
            await using var page = scopes.CreateAsyncScope();
            var db = page.ServiceProvider.GetRequiredService<PlatformDbContext>();
            // Deleted records can still have a published revision.
            var owners = await db.Database.SqlQuery<string>($"""
                SELECT DISTINCT owner_subject AS "Value" FROM website_certificates
                WHERE owner_subject > {after} ORDER BY owner_subject LIMIT 64
                """).ToArrayAsync(token);
            foreach (var owner in owners)
            {
                token.ThrowIfCancellationRequested();
                try { count += await NotifyAsync(owner, token); }
                catch (Exception) when (!token.IsCancellationRequested) { failed = true; }
            }
            if (owners.Length < 64) break;
            after = owners[^1];
        }
        if (failed) throw new InvalidOperationException("WEBSITE_EXPIRY_CHECK_INCOMPLETE");
        return count;
    }

    private async Task<int> NotifyAsync(string owner, CancellationToken token)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PlatformDbContext>();
        var reader = scope.ServiceProvider.GetRequiredService<IWebsiteExpiryReader>();
        var now = clock.GetUtcNow();
        var report = await reader.ReadAsync(owner, now, token);
        var notices = report.Items.Where(item => now - item.NotAfterUtc < TimeSpan.FromDays(180))
            .Select(item => new NotificationEvent
            {
                SourceKey = FormattableString.Invariant($"website-expiry:{item.CertificateId:N}:{item.Version}:{item.Stage}"),
                SourceId = item.CertificateId, SourceKind = "Certificate", Audience = "Subject", RecipientSubject = owner,
                Severity = item.Stage is "Expired" or "Day" ? "Critical" : "Warning",
                MessageCode = "WEBSITE_EXPIRY_" + item.Stage.ToUpperInvariant(),
                OccurredAtUtc = now, PublishedAtUtc = now, ExpiresAtUtc = now.AddDays(180)
            }).ToArray();
        if (notices.Length == 0) return 0;
        var keys = notices.Select(item => item.SourceKey).ToArray();
        var existing = await db.NotificationEvents.AsNoTracking().Where(item => keys.Contains(item.SourceKey))
            .Select(item => item.SourceKey).ToHashSetAsync(token);
        db.NotificationEvents.AddRange(notices.Where(item => !existing.Contains(item.SourceKey)));
        // The unique source key also protects against two overlapping Worker processes.
        return await db.SaveChangesAsync(token);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(15), clock);
        do
        {
            try { await CheckOnceAsync(stoppingToken); }
            catch (Exception) when (!stoppingToken.IsCancellationRequested) { CheckFailed(logger); }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    [LoggerMessage(EventId = 1842, Level = LogLevel.Warning, Message = "Website certificate expiry check incomplete. Retrying next interval.")]
    private static partial void CheckFailed(ILogger logger);
}
