using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.EntityFrameworkCore;
using WhaleDeck.Application.Models;
using WhaleDeck.Application.Sites;

namespace WhaleDeck.Infrastructure.Persistence;

public sealed partial class WebsitePublicationRepository
{
    public Task<WebsitePublicationCertificateStage> ReadCertificateStageAsync(TerminalActor actor, Guid id, Guid leaseToken,
        WebsitePublicationPolicy policy, Func<CancellationToken, Task> authorize, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(policy);
        WebsitePublicationCertificateStage? stage = null;
        return Transaction(async () =>
        {
            stage = null;
            var intent = await Owned(actor, id, token);
            var approval = await RequireRegistered(intent, token);
            if (intent.State != "Executing" || leaseToken == Guid.Empty || intent.LeaseToken != leaseToken ||
                intent.CompletedAtUtc is not null) throw Unavailable();
            _ = await Host(intent, token);
            var job = await db.OperationJobs.AsNoTracking().SingleAsync(row => row.Id == id, token);
            if (job.State != "Running" || job.CompletedAtUtc is not null || job.CancelRequestedAtUtc is not null || job.AgentOperationId != id)
                throw Unavailable();
            var plan = await db.WebsitePublicationPlans.AsNoTracking().SingleAsync(row => row.Id == id, token);
            var delivery = await db.WebsitePublicationDeliveries.AsNoTracking().SingleOrDefaultAsync(row => row.PlanId == id, token)
                ?? throw new InvalidOperationException("WEBSITE_PUBLICATION_DELIVERY_UNAVAILABLE");
            stage = WebsitePublicationCertificateStage.Create(actor, new(intent, leaseToken, approval.DraftVersion), policy, plan, delivery, clock);
            await RequireStageCertificate(stage, token);
            return stage;
        }, authorize, token, async ct =>
        {
            stage!.RequireCurrent(clock);
            await RequireStageCertificate(stage, ct);
            stage.RequireCurrent(clock);
        });
    }

    // Worker validates public metadata and expiry; only the Agent opens the encrypted envelope.
    private Task RequireStageCertificate(WebsitePublicationCertificateStage stage, CancellationToken token) =>
        RequirePublicTlsMaterial(stage.Expected, stage.Envelope.CertificateChainPem,
            stage.Dispatch.Plan.HostConfiguration.Sites.Single(site => site.Id == stage.Dispatch.SiteId).Hostnames, token);

    private async Task RequirePublicTlsMaterial(WebsiteCertificateDeliveryBinding expected, string chain,
        IReadOnlyList<string> hostnames, CancellationToken token)
    {
        await db.Database.ExecuteSqlRawAsync("SET LOCAL lock_timeout = '5s'", token);
        var ownerLock = "whaledeck:website-certificates:" + expected.Owner;
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({ownerLock},0))", token);
        var certificate = await db.WebsiteCertificates.AsNoTracking().SingleOrDefaultAsync(row => row.Id == expected.CertificateId &&
            row.OwnerSubject == expected.Owner && row.State == "Active" && row.Version == expected.CertificateVersion, token);
        if (certificate?.ProtectedKey is null || certificate.PublicSha256 != expected.PublicSha256 ||
            certificate.CertificateChainPem != chain ||
            WebsiteDraftWrite.Hash(certificate.CertificateChainPem + "\n" + certificate.InformationJson) != certificate.PublicSha256)
            throw new InvalidOperationException("WEBSITE_DRAFT_CERTIFICATE_UNAVAILABLE");
        try
        {
            using var leaf = X509Certificate2.CreateFromPem(certificate.CertificateChainPem);
            await WebsiteCertificateRevocationStore.RequireAllowedAsync(db, expected.Owner, leaf, token);
            var now = clock.GetUtcNow();
            if (now < new DateTimeOffset(leaf.NotBefore.ToUniversalTime()) || now >= new DateTimeOffset(leaf.NotAfter.ToUniversalTime()))
                throw new InvalidOperationException("WEBSITE_DRAFT_CERTIFICATE_UNAVAILABLE");
            foreach (var hostname in hostnames)
                if (!leaf.MatchesHostname(hostname.StartsWith('[') ? hostname[1..^1] : hostname, allowWildcards: true, allowCommonName: false))
                    throw new InvalidOperationException("WEBSITE_CERTIFICATE_HOST_MISMATCH");
        }
        catch (Exception error) when (error is CryptographicException or ArgumentException)
        { throw new InvalidOperationException("WEBSITE_DRAFT_CERTIFICATE_UNAVAILABLE"); }
    }
}
