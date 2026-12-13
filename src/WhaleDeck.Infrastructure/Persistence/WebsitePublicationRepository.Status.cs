using System.Data;
using Microsoft.EntityFrameworkCore;
using WhaleDeck.Application.Models;
using WhaleDeck.Application.Sites;

namespace WhaleDeck.Infrastructure.Persistence;

public sealed partial class WebsitePublicationRepository
{
    public Task<WebsiteDraftPage> ListOwnedDraftsAsync(TerminalActor actor, Guid? after, int take,
        Func<CancellationToken, Task> authorize, CancellationToken token)
    {
        Actor(actor); ArgumentNullException.ThrowIfNull(authorize);
        if (take is < 1 or > 100 || after == Guid.Empty) throw new ArgumentException("WEBSITE_DRAFT_PAGE_INVALID");
        return db.Database.CreateExecutionStrategy().ExecuteAsync<WebsiteDraftPage>(async _ =>
        {
            await authorize(token);
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, token);
            if (after is not null && !await db.WebsiteDrafts.AsNoTracking().AnyAsync(row => row.Id == after && row.OwnerSubject == actor.Subject, token))
                throw new KeyNotFoundException("WEBSITE_CURSOR_NOT_FOUND");
            var query = db.WebsiteDrafts.AsNoTracking().Where(row => row.OwnerSubject == actor.Subject && row.State == "Draft");
            if (after is { } cursor) query = query.Where(row => row.Id.CompareTo(cursor) > 0);
            var rows = await query.OrderBy(row => row.Id).Take(take + 1).ToArrayAsync(token);
            var selected = rows.Take(take).ToArray();
            var result = new WebsiteDraftPage(await new WebsiteDraftRepository(db, clock).Snapshots(selected, token),
                rows.Length > take ? selected[^1].Id : null);
            await authorize(token); token.ThrowIfCancellationRequested();
            await transaction.CommitAsync(token);
            return result;
        }, token);
    }

    public Task<WebsitePublicationStatus?> FindOwnedStatusAsync(TerminalActor actor, Guid siteId,
        Func<CancellationToken, Task> authorize, CancellationToken token)
    {
        Actor(actor); ArgumentNullException.ThrowIfNull(authorize);
        if (siteId == Guid.Empty) throw new ArgumentException("WEBSITE_DRAFT_INPUT_INVALID");
        return db.Database.CreateExecutionStrategy().ExecuteAsync<WebsitePublicationStatus?>(async _ =>
        {
            await authorize(token);
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, token);
            var draft = await db.WebsiteDrafts.AsNoTracking().SingleOrDefaultAsync(row => row.Id == siteId && row.OwnerSubject == actor.Subject, token);
            WebsitePublicationStatus? result = null;
            if (draft is not null)
            {
                var snapshot = (await new WebsiteDraftRepository(db, clock).Snapshots([draft], token))[0];
                var host = await db.WebsitePublicationHosts.AsNoTracking().SingleAsync(token);
                var published = await db.WebsitePublishedSites.AsNoTracking().SingleOrDefaultAsync(row => row.SiteId == siteId, token);
                WebsiteDraftSnapshot? publishedDraft = null;
                if (published?.IsActive == true)
                {
                    var revision = await db.WebsiteDraftRevisions.AsNoTracking().SingleAsync(row => row.Id == published.DraftRevisionId && row.SiteId == siteId, token);
                    publishedDraft = WebsiteDraftWrite.ReadSnapshot(revision.SnapshotJson, revision.SnapshotSha256);
                    if (publishedDraft.SiteId != siteId || publishedDraft.State != "Draft") throw WebsitePublicationData.Invalid();
                }
                var owned = db.WebsitePublicationIntents.AsNoTracking().Where(row => row.SiteId == siteId &&
                    row.ActorSubject == actor.Subject && row.LoginBinding == actor.LoginBinding);
                var latest = await owned.OrderByDescending(row => row.CreatedAtUtc).ThenByDescending(row => row.Id).FirstOrDefaultAsync(token);
                var active = host.ActiveIntentId is null ? null : await owned.SingleOrDefaultAsync(row => row.Id == host.ActiveIntentId, token);
                if (latest is not null) Validate(latest);
                if (active is not null) Validate(active);
                result = new(snapshot, published?.Version ?? 0, host.PublishedVersion, publishedDraft,
                    host.ActiveIntentId is not null, active is null ? null : View(active, false), latest is null ? null : View(latest, false));
            }
            await authorize(token); token.ThrowIfCancellationRequested();
            await transaction.CommitAsync(token);
            return result;
        }, token);
    }
}
