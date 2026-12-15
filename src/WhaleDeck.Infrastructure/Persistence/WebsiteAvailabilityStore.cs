using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using WhaleDeck.Application.Models;
using WhaleDeck.Application.Sites;
using WhaleDeck.Domain.Entities;

namespace WhaleDeck.Infrastructure.Persistence;

public sealed class WebsiteAvailabilityStore(PlatformDbContext db, IDataProtectionProvider protection,
    IWebsiteTrafficReader reader, TimeProvider clock) : IWebsiteAvailabilityStore
{
    private sealed record Grant(string? Name, string Binding, string InstanceId, string Topology);

    private IDataProtector Protector(WebsiteAvailabilityMonitor row) =>
        protection.CreateProtector("WhaleDeck.WebsiteAvailability.v1", row.OwnerSubject,
            FormattableString.Invariant($"{row.SiteId:N}:{row.PublishedVersion}:{row.Revision}:{row.ListenerIndex}:{row.HostnameIndex}"));

    private DbSet<WebsiteAvailabilityMonitor> Monitors => db.Set<WebsiteAvailabilityMonitor>();

    private static WebsiteAvailabilityView View(WebsiteAvailabilityMonitor row) => new(row.SiteId, row.PublishedVersion,
        row.Revision, row.ListenerIndex, row.HostnameIndex, row.State, row.ConsecutiveFailures,
        row.LastResult, row.LastStatus, row.CheckedAtUtc, row.DueAtUtc, row.IssueCode, row.PausedAtUtc);

    public async Task<WebsiteAvailabilityView> ReadAsync(string owner, Guid id, CancellationToken token)
    {
        var scope = await reader.FindAsync(owner, id, token) ?? throw new KeyNotFoundException("WEBSITE_NOT_FOUND");
        var row = await Monitors.AsNoTracking().SingleOrDefaultAsync(x => x.SiteId == id, token);
        if (await reader.FindAsync(owner, id, token) != scope) throw Changed();
        if (row is null) return new(id, scope.PublishedVersion, 0, 0, 0, "Disabled", 0, null, null, null, null);
        if (row.PublishedVersion != scope.PublishedVersion || row.OwnerSubject != owner) throw Changed();
        return View(row);
    }

    public Task<WebsiteAvailabilityView> ChangeAsync(TerminalActor actor, WebsiteTrafficScope scope,
        WebsiteAvailabilityChange change, Func<CancellationToken, Task> authorize, CancellationToken token) =>
        Locked(async ct =>
        {
            if (await reader.FindAsync(actor.Subject, scope.SiteId, ct) != scope) throw Changed();
            var row = await Monitors.SingleOrDefaultAsync(x => x.SiteId == scope.SiteId, ct);
            if ((row?.Revision ?? 0) != change.Revision || scope.PublishedVersion != change.PublishedVersion) throw Changed();
            if (row is null)
            {
                if (!change.Enabled) throw Changed();
                row = new() { SiteId = scope.SiteId, PublishedVersion = scope.PublishedVersion, OwnerSubject = actor.Subject };
                Monitors.Add(row);
            }
            if (row.OwnerSubject != actor.Subject || row.PublishedVersion != scope.PublishedVersion) throw Changed();
            if (!change.Enabled && (row.ListenerIndex != change.ListenerIndex || row.HostnameIndex != change.HostnameIndex))
                throw Changed();
            row.Revision++;
            row.ListenerIndex = change.ListenerIndex;
            row.HostnameIndex = change.HostnameIndex;
            row.State = change.Enabled ? "Pending" : "Disabled";
            row.IssueCode = null;
            row.PausedAtUtc = null;
            row.ConsecutiveFailures = 0;
            row.CheckedAtUtc = null;
            row.LastStatus = null;
            row.LastResult = null;
            row.LeaseUntilUtc = null;
            row.Lease = null;
            row.ProtectedGrant = change.Enabled ? Protector(row).Protect(JsonSerializer.SerializeToUtf8Bytes(
                new Grant(actor.Name, actor.LoginBinding, scope.InstanceId, scope.Topology))) : null;
            row.DueAtUtc = change.Enabled ? clock.GetUtcNow() : null;
            db.AuditEvents.Add(new AuditEvent
            {
                ActorSubject = actor.Subject, TraceId = actor.TraceId, TargetType = "website",
                TargetId = row.SiteId.ToString("D"), OccurredAtUtc = clock.GetUtcNow(),
                Action = change.Enabled ? "websites.availability.enable" : "websites.availability.disable",
                DetailJson = JsonSerializer.Serialize(new { row.PublishedVersion, row.Revision, row.ListenerIndex, row.HostnameIndex })
            });
            return View(row);
        }, authorize, token);

    public async Task<WebsiteAvailabilityClaim?> ClaimAsync(CancellationToken token)
    {
        var now = clock.GetUtcNow();
        var row = await Monitors.AsNoTracking().Where(r => r.DueAtUtc <= now &&
                (r.LeaseUntilUtc == null || r.LeaseUntilUtc <= now))
            .OrderBy(r => r.DueAtUtc).ThenBy(r => r.SiteId).FirstOrDefaultAsync(token);
        if (row is null) return null;
        var lease = Guid.NewGuid();
        var updated = await Monitors.Where(r => r.SiteId == row.SiteId && r.Revision == row.Revision &&
                r.PublishedVersion == row.PublishedVersion && r.OwnerSubject == row.OwnerSubject && r.DueAtUtc <= now &&
                (r.LeaseUntilUtc == null || r.LeaseUntilUtc <= now))
            .ExecuteUpdateAsync(set => set.SetProperty(r => r.Lease, lease)
                .SetProperty(r => r.LeaseUntilUtc, now.AddMinutes(2)), token);
        return updated == 1 ? new(row.SiteId, row.PublishedVersion, row.ListenerIndex, row.HostnameIndex, lease, row.OwnerSubject) : null;
    }

    private IQueryable<WebsiteAvailabilityMonitor> Claimed(WebsiteAvailabilityClaim claim)
    {
        var now = clock.GetUtcNow();
        return Monitors.Where(r => r.SiteId == claim.SiteId && r.OwnerSubject == claim.Owner &&
            r.PublishedVersion == claim.PublishedVersion && r.ListenerIndex == claim.ListenerIndex &&
            r.HostnameIndex == claim.HostnameIndex && r.Lease == claim.Lease && r.LeaseUntilUtc > now && r.DueAtUtc <= now);
    }

    public Task<bool> CurrentAsync(WebsiteAvailabilityClaim claim, CancellationToken token) =>
        Claimed(claim).AnyAsync(token);

    public async Task<WebsiteAvailabilityApproval> ApprovalAsync(WebsiteAvailabilityClaim claim, CancellationToken token)
    {
        var row = await Claimed(claim).AsNoTracking().SingleOrDefaultAsync(token) ?? throw Changed();
        var grant = JsonSerializer.Deserialize<Grant>(Protector(row).Unprotect(row.ProtectedGrant!)) ?? throw Changed();
        return new(new(claim.Owner, grant.Name, [], grant.Binding, $"availability-{claim.Lease:N}", null),
            grant.InstanceId, grant.Topology);
    }

    public Task FinishAsync(WebsiteAvailabilityClaim claim, WebsiteTrafficScope? scope, string result, int? status,
        CancellationToken token, WebsiteAvailabilityIssue? issue = null) => Locked(async ct =>
        {
            // Lock the lease as well as the publication catalogue. A late reply must not win over a new claim.
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT site_id FROM website_availability_monitors WHERE site_id={claim.SiteId} FOR UPDATE", ct);
            var row = await Claimed(claim).SingleOrDefaultAsync(ct);
            if (row is null) return false;
            var now = clock.GetUtcNow();
            row.Lease = null;
            row.LeaseUntilUtc = null;
            var current = await reader.FindAsync(claim.Owner, claim.SiteId, ct);
            if (current is null || current.PublishedVersion != claim.PublishedVersion || scope is not null && scope != current)
            {
                row.DueAtUtc = now.AddMinutes(1);
                return false;
            }
            var next = WebsiteAvailabilityTransition.Next(row.State, row.ConsecutiveFailures, row.LastResult, result, status);
            row.State = next.State;
            row.IssueCode = issue?.ToString();
            row.PausedAtUtc = result == "Paused" && issue is not null ? now : null;
            row.ConsecutiveFailures = next.Failures;
            if (result == "Paused")
            {
                row.ProtectedGrant = null;
                row.DueAtUtc = null;
                row.CheckedAtUtc = null;
                row.LastResult = null;
                row.LastStatus = null;
                row.Revision++;
            }
            else
            {
                row.DueAtUtc = now.AddMinutes(5);
                row.CheckedAtUtc = now;
                row.LastResult = result;
                row.LastStatus = status;
            }
            if (next.Notice is { } code)
                db.NotificationEvents.Add(new NotificationEvent
                {
                    SourceKey = $"website-availability:{claim.Lease:N}", SourceId = claim.SiteId, SourceKind = "Website",
                    Audience = "Subject", RecipientSubject = claim.Owner, MessageCode = code,
                    Severity = next.State switch { "Up" => "Info", "Down" => "Critical", _ => "Warning" },
                    OccurredAtUtc = now, PublishedAtUtc = now, ExpiresAtUtc = now.AddDays(30)
                });
            return true;
        }, _ => Task.CompletedTask, token);

    private Task<T> Locked<T>(Func<CancellationToken, Task<T>> work, Func<CancellationToken, Task> authorize, CancellationToken token) =>
        db.Database.CreateExecutionStrategy().ExecuteAsync(async ct =>
        {
            if (db.ChangeTracker.HasChanges() || db.Database.CurrentTransaction is not null ||
                System.Transactions.Transaction.Current is not null) throw Changed();
            var prior = db.ChangeTracker.Entries().Select(e => e.Entity).ToHashSet(ReferenceEqualityComparer.Instance);
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            try
            {
                await db.Database.ExecuteSqlRawAsync("SET LOCAL lock_timeout='5s'", ct);
                await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(41307401)", ct);
                await authorize(ct);
                var value = await work(ct);
                await db.SaveChangesAsync(ct);
                await authorize(ct);
                await transaction.CommitAsync(ct);
                return value;
            }
            finally
            {
                foreach (var entry in db.ChangeTracker.Entries().Where(e => !prior.Contains(e.Entity)).ToArray())
                    entry.State = EntityState.Detached;
            }
        }, token);

    private static InvalidOperationException Changed() => new("WEBSITE_PUBLICATION_CHANGED");
}
