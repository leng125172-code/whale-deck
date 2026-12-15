using Microsoft.EntityFrameworkCore;
using WhaleDeck.Application.Sites;

namespace WhaleDeck.Infrastructure.Persistence;

public sealed class WebsiteExpiryReader(PlatformDbContext db) : IWebsiteExpiryReader
{
    private sealed record Row(Guid Id, long Version, string Name, DateTimeOffset NotAfter, bool IsCurrent,
        Guid? SiteId, string? SiteName);

    public async Task<WebsiteExpiryReport> ReadAsync(string subject, DateTimeOffset now, CancellationToken token)
    {
        // One statement snapshot. A saved replacement doesn't rotate the already published revision.
        // Read only public fields from the current record and the immutable save receipts.
        var rows = await db.Database.SqlQuery<Row>($"""
            WITH published AS (
                SELECT p.site_id, r.snapshot_json::jsonb->>'displayName' AS site_name,
                       (r.snapshot_json::jsonb->'tls'->>'certificateId')::uuid AS cert,
                       (r.snapshot_json::jsonb->'tls'->>'certificateVersion')::bigint AS ver
                FROM website_published_sites p
                JOIN website_draft_revisions r ON r.id=p.draft_revision_id AND r.site_id=p.site_id
                JOIN website_drafts d ON d.id=p.site_id AND d.owner_subject=r.actor_subject
                WHERE p.is_active AND r.actor_subject={subject} AND r.snapshot_json::jsonb->'tls' IS NOT NULL
            )
            SELECT c.id AS "Id", c.version AS "Version", c.display_name AS "Name",
                   (c.information_json::jsonb->>'NotAfterUtc')::timestamptz AS "NotAfter",
                   true AS "IsCurrent", NULL::uuid AS "SiteId", NULL::text AS "SiteName"
            FROM website_certificates c WHERE c.owner_subject={subject} AND c.state='Active'
            UNION ALL
            SELECT p.cert, p.ver, h.snapshot_json::jsonb->>'DisplayName',
                   (h.snapshot_json::jsonb->'Information'->>'NotAfterUtc')::timestamptz,
                   false, p.site_id, p.site_name
            FROM published p
            LEFT JOIN website_certificate_changes h ON h.owner_subject={subject} AND h.certificate_id=p.cert
                AND (h.snapshot_json::jsonb->>'Version')::bigint=p.ver AND h.snapshot_json::jsonb->>'State'='Active'
            LIMIT 713
            """).ToArrayAsync(token);
        // At most 200 active certificates plus 512 published sites. Never return partial results.
        if (rows.Length > 712) throw new InvalidOperationException("WEBSITE_EXPIRY_DATA_INVALID");
        var items = new List<WebsiteExpiryItem>();
        foreach (var group in rows.GroupBy(row => (row.Id, row.Version)))
        {
            var first = group.First();
            if (first.Id == Guid.Empty || first.Version < 1 || string.IsNullOrWhiteSpace(first.Name) ||
                group.Any(row => row.Name != first.Name || row.NotAfter != first.NotAfter ||
                    (!row.IsCurrent && (row.SiteId is null || string.IsNullOrWhiteSpace(row.SiteName)))))
                throw new InvalidOperationException("WEBSITE_EXPIRY_DATA_INVALID");
            var sites = group.Where(row => !row.IsCurrent).OrderBy(row => row.SiteId)
                .Select(row => new WebsiteExpirySite(row.SiteId!.Value, row.SiteName!)).ToArray();
            if (sites.DistinctBy(site => site.SiteId).Count() != sites.Length)
                throw new InvalidOperationException("WEBSITE_EXPIRY_DATA_INVALID");
            if (WebsiteCertificateExpiry.Stage(first.NotAfter, now) is { } stage)
                items.Add(new(first.Id, first.Version, first.Name, first.NotAfter, group.Any(row => row.IsCurrent), stage, sites));
        }
        return new(now, items.OrderBy(item => item.NotAfterUtc).ThenBy(item => item.CertificateId).ThenBy(item => item.Version).ToArray());
    }
}
