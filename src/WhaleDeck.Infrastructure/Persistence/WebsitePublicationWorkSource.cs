using Microsoft.EntityFrameworkCore;
using WhaleDeck.Application.Models;
using WhaleDeck.Application.Sites;

namespace WhaleDeck.Infrastructure.Persistence;

public sealed class WebsitePublicationWorkSource(PlatformDbContext db) : IWebsitePublicationWorkSource
{
    public async Task<WebsitePublicationCandidate?> NextAsync(CancellationToken token)
    {
        var row = await (from intent in db.WebsitePublicationIntents.AsNoTracking()
            join plan in db.WebsitePublicationPlans.AsNoTracking() on intent.Id equals plan.Id
            join job in db.OperationJobs.AsNoTracking() on intent.Id equals job.Id
            join host in db.WebsitePublicationHosts.AsNoTracking() on intent.Id equals host.ActiveIntentId
            where host.Id == 1 && plan.State == "Registered" && plan.RequestSha256 == intent.RequestSha256 &&
                plan.ActorSubject == intent.ActorSubject && plan.LoginBinding == intent.LoginBinding &&
                intent.CompletedAtUtc == null && job.CompletedAtUtc == null &&
                (intent.State == "Queued" && job.State == "Queued" && job.CancelRequestedAtUtc == null ||
                 (intent.State == "Executing" || intent.State == "Unknown") && (job.State == "Running" || job.State == "Unknown"))
            orderby intent.CreatedAtUtc, intent.Id
            select intent).FirstOrDefaultAsync(token);
        if (row is null) return null;
        var actor = new TerminalActor(row.ActorSubject, null, [], row.LoginBinding, row.TraceId, null);
        WebsitePublicationData.Actor(actor);
        var runtime = WebsiteRuntimeBinding.Create(row.HostResourceId, row.ContentRootId, row.RuntimeInstanceId,
            row.TopologySha256, WebsitePublicationData.Allocation(row));
        return new(row.Id, row.Version, row.State, actor, runtime);
    }
}
