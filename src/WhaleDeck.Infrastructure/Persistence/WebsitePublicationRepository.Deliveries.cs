using Microsoft.EntityFrameworkCore;
using WhaleDeck.Application.Sites;
using WhaleDeck.Domain.Entities;

namespace WhaleDeck.Infrastructure.Persistence;

public sealed partial class WebsitePublicationRepository
{
    private async Task<string?> StoreDelivery(WebsitePublicationPlan plan, WebsiteDraftSnapshot selected, CancellationToken token)
    {
        if (selected.Tls is null) return null;
        if (runtimeSealer is null) throw new InvalidOperationException("WEBSITE_CERTIFICATE_DELIVERY_UNAVAILABLE");
        _ = await new WebsitePublicationDeliveryRetentionRepository(db).RetireAsync(256, token);
        if (await db.WebsitePublicationDeliveries.CountAsync(token) >= 4096)
            throw new InvalidOperationException("WEBSITE_PUBLICATION_DELIVERY_RETENTION_REQUIRED");
        // BuildIntent already holds the catalogue and this certificate owner's advisory lock.
        var binding = WebsitePublicationDeliveryData.Binding(plan);
        var certificate = await db.WebsiteCertificates.AsNoTracking().SingleOrDefaultAsync(row => row.Id == binding.CertificateId &&
            row.OwnerSubject == binding.Owner && row.Version == binding.CertificateVersion && row.State == "Active", token);
        if (certificate?.ProtectedKey is null || certificate.PublicSha256 != binding.PublicSha256)
            throw new InvalidOperationException("WEBSITE_DRAFT_CERTIFICATE_UNAVAILABLE");
        token.ThrowIfCancellationRequested();
        var envelope = runtimeSealer.Seal(binding, certificate.CertificateChainPem, certificate.ProtectedKey, clock);
        token.ThrowIfCancellationRequested();
        var delivery = WebsitePublicationDeliveryData.Create(plan, envelope);
        db.WebsitePublicationDeliveries.Add(delivery);
        return delivery.EnvelopeSha256;
    }

    private async Task RequireDelivery(WebsitePublicationPlan plan, CancellationToken token)
    {
        var approval = WebsitePublicationApproval.Read(plan);
        if (approval.Action != "Publish" || approval.Tls is null) return;
        var delivery = await db.WebsitePublicationDeliveries.AsNoTracking().SingleOrDefaultAsync(row => row.PlanId == plan.Id, token)
            ?? throw new InvalidOperationException("WEBSITE_PUBLICATION_DELIVERY_UNAVAILABLE");
        var envelope = WebsitePublicationDeliveryData.Read(delivery, plan);
        envelope.Binding.RequireCurrent(clock);
    }
}
