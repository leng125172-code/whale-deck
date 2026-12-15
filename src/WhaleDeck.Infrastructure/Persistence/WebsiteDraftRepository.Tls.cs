using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.EntityFrameworkCore;
using WhaleDeck.Application.Sites;
using WhaleDeck.Domain.Entities;

namespace WhaleDeck.Infrastructure.Persistence;

public sealed partial class WebsiteDraftRepository
{
    private async Task<WebsiteDraftTlsSnapshot?> ResolveTls(WebsiteDraftWrite command, CancellationToken token)
        => await ValidateTlsAsync(command.ActorSubject, command.Routing, command.Tls, token);

    internal async Task<WebsiteDraftTlsSnapshot?> ValidateTlsAsync(string owner, StaticSiteDefinition routing,
        WebsiteDraftTlsChange? selected, CancellationToken token)
    {
        if (selected is not { } tls) return null;
        // Certificate writes use this same owner lock. Hold it until the draft commits.
        await db.Database.ExecuteSqlRawAsync("SET LOCAL lock_timeout = '5s'", token);
        var lockName = "whaledeck:website-certificates:" + owner;
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({lockName},0))", token);
        var row = await db.WebsiteCertificates.AsNoTracking().SingleOrDefaultAsync(row => row.Id == tls.CertificateId &&
            row.OwnerSubject == owner && row.State == "Active" && row.Version == tls.CertificateVersion, token);
        if (row?.ProtectedKey is null || WebsiteDraftWrite.Hash(row.CertificateChainPem + "\n" + row.InformationJson) != row.PublicSha256 ||
            certificateProtector?.State(new(owner, row.Id, row.Version, row.PublicSha256), row.ProtectedKey) != "stored")
            throw new InvalidOperationException("WEBSITE_DRAFT_CERTIFICATE_UNAVAILABLE");
        try
        {
            using var leaf = X509Certificate2.CreateFromPem(row.CertificateChainPem);
            await WebsiteCertificateRevocationStore.RequireAllowedAsync(db, owner, leaf, token);
            var now = clock.GetUtcNow();
            if (now < new DateTimeOffset(leaf.NotBefore.ToUniversalTime())) throw new InvalidOperationException("WEBSITE_CERTIFICATE_NOT_YET_VALID");
            if (now >= new DateTimeOffset(leaf.NotAfter.ToUniversalTime())) throw new InvalidOperationException("WEBSITE_CERTIFICATE_EXPIRED");
            foreach (var hostname in routing.Hostnames)
            {
                var name = hostname.StartsWith('[') ? hostname[1..^1] : hostname;
                if (!leaf.MatchesHostname(name, allowWildcards: true, allowCommonName: false))
                    throw new InvalidOperationException("WEBSITE_CERTIFICATE_HOST_MISMATCH");
            }
        }
        catch (Exception error) when (error is CryptographicException or ArgumentException)
        { throw new InvalidOperationException("WEBSITE_DRAFT_CERTIFICATE_UNAVAILABLE"); }
        return WebsiteDraftTls.Normalize(new WebsiteDraftTlsSnapshot(row.Id, row.Version, row.PublicSha256, tls.Listeners), routing);
    }

    private static WebsiteDraftTlsSnapshot? ReadTls(WebsiteDraftRecord row, IReadOnlyCollection<WebsiteDraftListener> listeners,
        StaticSiteDefinition routing)
    {
        var selected = listeners.Where(listener => listener.SiteId == row.Id && listener.UsesTls)
            .Select(listener => new SiteListener(listener.Address, listener.Port)).ToArray();
        if (row.CertificateId is null && row.CertificateVersion is null && row.CertificatePublicSha256 is null && selected.Length == 0)
            return null;
        if (row.CertificateId is null || row.CertificateVersion is null || row.CertificatePublicSha256 is null)
            throw new InvalidOperationException("WEBSITE_DRAFT_CATALOG_INCONSISTENT");
        return WebsiteDraftTls.Normalize(new WebsiteDraftTlsSnapshot(row.CertificateId.Value, row.CertificateVersion.Value,
            row.CertificatePublicSha256, selected), routing);
    }
}
