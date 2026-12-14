using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using WhaleDeck.Application.Models;
using WhaleDeck.Application.Sites;
using WhaleDeck.Domain.Entities;

namespace WhaleDeck.Infrastructure.Persistence;

public sealed partial class WebsitePublicationRepository
{
    public Task<WebsitePublicationLease> StartTlsAsync(TerminalActor actor, Guid id, long version,
        WebsitePublicationPolicy policy, Func<CancellationToken, Task> authorize, CancellationToken token) =>
        Start(actor, id, version, true, authorize, policy, token);

    private static bool RequiresTls(WebsitePublicationIntent intent) => WebsitePublicationData.Read(intent.BeforeJson, intent.BeforeSha256)
        .Concat(WebsitePublicationData.Read(intent.TargetJson, intent.TargetSha256)).Any(site => site.Draft.Tls is not null);

    private static void RequireRuntimePolicy(WebsitePublicationIntent intent, WebsitePublicationPolicy policy)
    {
        var runtime = WebsiteRuntimeBinding.Create(intent.HostResourceId, intent.ContentRootId, intent.RuntimeInstanceId,
            intent.TopologySha256, WebsitePublicationData.Allocation(intent));
        if (JsonSerializer.Serialize(runtime, WebsitePublicationData.Json) != JsonSerializer.Serialize(policy.Runtime, WebsitePublicationData.Json))
            throw new InvalidOperationException("WEBSITE_PUBLICATION_RUNTIME_CHANGED");
    }

    private async Task RequireCurrentPublicationMaterial(WebsitePublicationIntent intent, CancellationToken token)
    {
        if (intent.Action != "Publish") return;
        var selected = WebsitePublicationData.Read(intent.TargetJson, intent.TargetSha256).Single(site => site.Draft.SiteId == intent.SiteId).Draft;
        if (selected.Tls is null) return;
        var plan = await db.WebsitePublicationPlans.AsNoTracking().SingleAsync(row => row.Id == intent.Id, token);
        var delivery = await db.WebsitePublicationDeliveries.AsNoTracking().SingleOrDefaultAsync(row => row.PlanId == plan.Id, token)
            ?? throw new InvalidOperationException("WEBSITE_PUBLICATION_DELIVERY_UNAVAILABLE");
        var envelope = WebsitePublicationDeliveryData.Read(delivery, plan);
        envelope.Binding.RequireCurrent(clock);
        await RequirePublicTlsMaterial(envelope.Binding, envelope.CertificateChainPem, selected.Routing.Hostnames, token);
        envelope.Binding.RequireCurrent(clock);
    }
}
