using Microsoft.EntityFrameworkCore;
using WhaleDeck.Application.Sites;

namespace WhaleDeck.Infrastructure.Persistence;

public sealed class WebsiteTrafficReader(PlatformDbContext db) : IWebsiteTrafficReader
{
    public Task<WebsiteTrafficScope?> FindAsync(string owner, Guid siteId, CancellationToken token) =>
        (from draft in db.WebsiteDrafts.AsNoTracking()
         join published in db.WebsitePublishedSites.AsNoTracking() on draft.Id equals published.SiteId
         join revision in db.WebsiteDraftRevisions.AsNoTracking() on published.DraftRevisionId equals revision.Id
         from host in db.WebsitePublicationHosts.AsNoTracking()
         where draft.Id == siteId && draft.OwnerSubject == owner && draft.State == "Draft" && published.IsActive &&
             revision.SiteId == siteId && revision.ActorSubject == owner && host.Id == 1 && host.ActiveIntentId == null &&
             host.ContentRootId == draft.ContentRootId && host.RuntimeInstanceId != null && host.TopologySha256 != null
         select new WebsiteTrafficScope(siteId, host.RuntimeInstanceId!, host.TopologySha256!, published.Version, host.Version, host.Generation))
         .SingleOrDefaultAsync(token);
}
