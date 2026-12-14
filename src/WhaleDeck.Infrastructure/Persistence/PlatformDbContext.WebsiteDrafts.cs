using Microsoft.EntityFrameworkCore;
using WhaleDeck.Domain.Entities;

namespace WhaleDeck.Infrastructure.Persistence;

public sealed partial class PlatformDbContext
{
    public DbSet<WebsiteDraftRecord> WebsiteDrafts => Set<WebsiteDraftRecord>();
    public DbSet<WebsiteDraftListener> WebsiteDraftListeners => Set<WebsiteDraftListener>();
    public DbSet<WebsiteDraftHostname> WebsiteDraftHostnames => Set<WebsiteDraftHostname>();
    public DbSet<WebsiteDraftRevision> WebsiteDraftRevisions => Set<WebsiteDraftRevision>();
    public DbSet<WebsiteCatalogState> WebsiteCatalogStates => Set<WebsiteCatalogState>();

    private static void ConfigureWebsiteDrafts(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<WebsiteCatalogState>(entity =>
        {
            entity.ToTable("website_catalog_state", table => table.HasCheckConstraint("ck_website_catalog_singleton", "id = 1 AND revision >= 0"));
            entity.HasKey(row => row.Id);
            entity.Property(row => row.Id).ValueGeneratedNever();
            entity.Property(row => row.Revision).IsConcurrencyToken();
            entity.HasData(new WebsiteCatalogState { Id = 1, Revision = 0 });
        });
        modelBuilder.Entity<WebsiteDraftRecord>(entity =>
        {
            entity.ToTable("website_drafts", table =>
            {
                table.HasCheckConstraint("ck_website_draft_identity", "id <> '00000000-0000-0000-0000-000000000000'::uuid AND length(btrim(owner_subject)) > 0 AND content_root_id ~ '^[a-z0-9][a-z0-9._-]{0,95}$'");
                table.HasCheckConstraint("ck_website_draft_name", "length(btrim(display_name)) > 0 AND display_name !~ '[[:cntrl:]]'");
                table.HasCheckConstraint("ck_website_draft_version", "version >= 1 AND catalog_revision >= 1");
                table.HasCheckConstraint("ck_website_draft_tls", """
                    ((certificate_id IS NULL AND certificate_version IS NULL AND certificate_public_sha256 IS NULL) OR
                     (certificate_id IS NOT NULL AND certificate_id <> '00000000-0000-0000-0000-000000000000'::uuid
                      AND certificate_version >= 1 AND certificate_public_sha256 ~ '^[a-f0-9]{64}$')) IS TRUE
                    """);
                table.HasCheckConstraint("ck_website_draft_state", """
                    (updated_at_utc >= created_at_utc AND
                      ((state = 'Draft' AND deleted_at_utc IS NULL) OR
                       (state = 'DeletedDraft' AND deleted_at_utc = updated_at_utc))) IS TRUE
                    """);
            });
            entity.HasKey(row => row.Id);
            entity.Property(row => row.Id).ValueGeneratedNever();
            entity.Property(row => row.OwnerSubject).HasMaxLength(256).UseCollation("C");
            entity.Property(row => row.ContentRootId).HasMaxLength(96).UseCollation("C");
            entity.Property(row => row.DisplayName).HasMaxLength(96);
            entity.Property(row => row.State).HasMaxLength(16);
            entity.Property(row => row.CertificatePublicSha256).HasMaxLength(64);
            entity.Property(row => row.Version).IsConcurrencyToken();
            entity.HasIndex(row => new { row.OwnerSubject, row.CreatedAtUtc, row.Id });
            entity.HasOne<ManagedResource>().WithOne().HasForeignKey<WebsiteDraftRecord>(row => row.Id).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<WebsiteCertificateRecord>().WithMany().HasForeignKey(row => new { row.OwnerSubject, row.CertificateId })
                .HasPrincipalKey(row => new { row.OwnerSubject, row.Id }).OnDelete(DeleteBehavior.Restrict);
        });
        modelBuilder.Entity<WebsiteDraftListener>(entity =>
        {
            entity.ToTable("website_draft_listeners", table =>
            {
                table.HasCheckConstraint("ck_website_draft_listener", "port BETWEEN 1 AND 65535 AND address ~ '^[0-9a-f:.]{2,45}$' AND family(address::inet) IN (4,6)");
            });
            entity.HasKey(row => new { row.SiteId, row.Address, row.Port });
            entity.Property(row => row.Address).HasMaxLength(45).UseCollation("C");
            entity.HasIndex(row => new { row.Address, row.Port });
            entity.HasOne<WebsiteDraftRecord>().WithMany().HasForeignKey(row => row.SiteId).OnDelete(DeleteBehavior.Restrict);
        });
        modelBuilder.Entity<WebsiteDraftHostname>(entity =>
        {
            entity.ToTable("website_draft_hostnames", table =>
            {
                table.HasCheckConstraint("ck_website_draft_hostname", """
                    length(name) BETWEEN 1 AND 253 AND name = lower(name)
                    AND name !~ '[^a-z0-9.\[\]:-]'
                    """);
            });
            entity.HasKey(row => new { row.SiteId, row.Name });
            entity.Property(row => row.Name).HasMaxLength(253).UseCollation("C");
            entity.HasIndex(row => row.Name);
            entity.HasOne<WebsiteDraftRecord>().WithMany().HasForeignKey(row => row.SiteId).OnDelete(DeleteBehavior.Restrict);
        });
        modelBuilder.Entity<WebsiteDraftRevision>(entity =>
        {
            entity.ToTable("website_draft_revisions", table =>
            {
                table.HasCheckConstraint("ck_website_draft_revision_identity", "id <> '00000000-0000-0000-0000-000000000000'::uuid AND idempotency_key <> '00000000-0000-0000-0000-000000000000'::uuid AND length(btrim(actor_subject)) > 0 AND login_binding ~ '^[a-fA-F0-9]{64}$'");
                table.HasCheckConstraint("ck_website_draft_revision_action", """
                    site_version = previous_version + 1 AND catalog_revision >= 1 AND
                    ((action = 'Create' AND previous_version = 0) OR
                     (action IN ('Replace','DeleteDraft') AND previous_version >= 1))
                    """);
                table.HasCheckConstraint("ck_website_draft_revision_snapshot", """
                    octet_length(snapshot_json) BETWEEN 1 AND 32768 AND jsonb_typeof(snapshot_json::jsonb) = 'object'
                    AND request_sha256 ~ '^[a-f0-9]{64}$'
                    AND snapshot_sha256 = encode(sha256(convert_to(snapshot_json,'UTF8')),'hex')
                    """);
            });
            entity.HasKey(row => row.Id);
            entity.Property(row => row.Id).ValueGeneratedNever();
            entity.Property(row => row.ActorSubject).HasMaxLength(256).UseCollation("C");
            entity.Property(row => row.LoginBinding).HasMaxLength(64);
            entity.Property(row => row.TraceId).HasMaxLength(128);
            entity.Property(row => row.Action).HasMaxLength(16);
            entity.Property(row => row.RequestSha256).HasMaxLength(64);
            entity.Property(row => row.SnapshotSha256).HasMaxLength(64);
            entity.Property(row => row.SnapshotJson).HasColumnType("text");
            entity.HasIndex(row => new { row.ActorSubject, row.IdempotencyKey }).IsUnique();
            entity.HasIndex(row => new { row.SiteId, row.SiteVersion }).IsUnique();
            entity.HasIndex(row => row.CatalogRevision).IsUnique();
            entity.HasOne<WebsiteDraftRecord>().WithMany().HasForeignKey(row => row.SiteId).OnDelete(DeleteBehavior.Restrict);
        });
    }
}
