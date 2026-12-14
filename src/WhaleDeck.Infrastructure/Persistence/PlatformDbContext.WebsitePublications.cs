using Microsoft.EntityFrameworkCore;
using WhaleDeck.Domain.Entities;

namespace WhaleDeck.Infrastructure.Persistence;

public sealed partial class PlatformDbContext
{
    public DbSet<WebsitePublicationHost> WebsitePublicationHosts => Set<WebsitePublicationHost>();
    public DbSet<WebsitePublicationIntent> WebsitePublicationIntents => Set<WebsitePublicationIntent>();
    public DbSet<WebsitePublishedSite> WebsitePublishedSites => Set<WebsitePublishedSite>();
    public DbSet<WebsitePublicationEvent> WebsitePublicationEvents => Set<WebsitePublicationEvent>();

    public DbSet<WebsitePublicationPlan> WebsitePublicationPlans => Set<WebsitePublicationPlan>();

    private static void ConfigureWebsitePublications(ModelBuilder modelBuilder)
    {
        ConfigureWebsitePublicationDeliveries(modelBuilder);
        modelBuilder.Entity<WebsitePublicationPlan>(entity =>
        {
            entity.ToTable("website_publication_plans", table =>
            {
                table.HasCheckConstraint("ck_website_publication_plan_identity", "id <> '00000000-0000-0000-0000-000000000000'::uuid AND idempotency_key <> '00000000-0000-0000-0000-000000000000'::uuid AND length(btrim(actor_subject)) > 0 AND login_binding ~ '^[A-F0-9]{64}$' AND request_sha256 ~ '^[a-f0-9]{64}$'");
                table.HasCheckConstraint("ck_website_publication_plan_json", "octet_length(plan_json) BETWEEN 2 AND 32768 AND jsonb_typeof(plan_json::jsonb) = 'object' AND plan_sha256 = encode(sha256(convert_to(plan_json,'UTF8')),'hex')");
                table.HasCheckConstraint("ck_website_publication_plan_state", "(expires_at_utc = created_at_utc + interval '5 minutes' AND ((state = 'Ready' AND settled_at_utc IS NULL) OR (state = 'Registered' AND settled_at_utc >= created_at_utc AND settled_at_utc < expires_at_utc) OR (state = 'Expired' AND settled_at_utc >= expires_at_utc))) IS TRUE");
            });
            entity.HasKey(row => row.Id); entity.Property(row => row.Id).ValueGeneratedNever();
            entity.Property(row => row.ActorSubject).HasMaxLength(256).UseCollation("C");
            entity.Property(row => row.LoginBinding).HasMaxLength(64).UseCollation("C");
            entity.Property(row => row.RequestSha256).HasMaxLength(64); entity.Property(row => row.PlanSha256).HasMaxLength(64);
            entity.Property(row => row.State).HasMaxLength(16).IsConcurrencyToken(); entity.Property(row => row.PlanJson).HasColumnType("text");
            entity.HasIndex(row => new { row.ActorSubject, row.IdempotencyKey }).IsUnique();
            entity.HasOne<WebsiteDraftRecord>().WithMany().HasForeignKey(row => row.SiteId).OnDelete(DeleteBehavior.Restrict);
        });
        modelBuilder.Entity<WebsitePublicationHost>(entity =>
        {
            entity.ToTable("website_publication_host", table =>
            {
                table.HasCheckConstraint("ck_website_publication_host", "id = 1 AND version >= 0 AND published_version >= 0 AND generation ~ '^[a-f0-9]{64}$'");
                table.HasCheckConstraint("ck_website_publication_host_runtime", """
                    ((host_resource_id IS NULL AND content_root_id IS NULL AND runtime_instance_id IS NULL AND topology_sha256 IS NULL AND active_intent_id IS NULL AND published_version = 0)
                    OR (host_resource_id ~ '^[a-z0-9][a-z0-9._-]{0,95}$' AND content_root_id ~ '^[a-z0-9][a-z0-9._-]{0,95}$'
                      AND runtime_instance_id ~ '^[a-f0-9]{64}$' AND topology_sha256 ~ '^[a-f0-9]{64}$')) IS TRUE
                    """);
            });
            entity.HasKey(row => row.Id); entity.Property(row => row.Id).ValueGeneratedNever();
            entity.Property(row => row.Version).IsConcurrencyToken();
            entity.Property(row => row.Generation).HasMaxLength(64);
            entity.Property(row => row.HostResourceId).HasMaxLength(96); entity.Property(row => row.ContentRootId).HasMaxLength(96);
            entity.Property(row => row.RuntimeInstanceId).HasMaxLength(64); entity.Property(row => row.TopologySha256).HasMaxLength(64);
            entity.HasOne<WebsitePublicationIntent>().WithMany().HasForeignKey(row => row.ActiveIntentId).OnDelete(DeleteBehavior.Restrict);
            entity.HasData(new WebsitePublicationHost { Id = 1, Generation = new('0', 64) });
        });
        modelBuilder.Entity<WebsitePublicationIntent>(entity =>
        {
            entity.ToTable("website_publication_intents", table =>
            {
                table.HasCheckConstraint("ck_website_publication_intent_identity", """
                    id <> '00000000-0000-0000-0000-000000000000'::uuid AND idempotency_key <> '00000000-0000-0000-0000-000000000000'::uuid
                    AND length(btrim(actor_subject)) > 0 AND login_binding ~ '^[A-F0-9]{64}$' AND length(trace_id) > 0
                    AND host_resource_id ~ '^[a-z0-9][a-z0-9._-]{0,95}$' AND content_root_id ~ '^[a-z0-9][a-z0-9._-]{0,95}$'
                    AND runtime_instance_id ~ '^[a-f0-9]{64}$' AND topology_sha256 ~ '^[a-f0-9]{64}$'
                    AND expected_host_version >= 0 AND expected_published_version >= 0 AND action IN ('Publish','Unpublish')
                    """);
                table.HasCheckConstraint("ck_website_publication_intent_snapshots", """
                    request_sha256 ~ '^[a-f0-9]{64}$' AND previous_generation ~ '^[a-f0-9]{64}$' AND target_generation ~ '^[a-f0-9]{64}$'
                    AND octet_length(before_json) BETWEEN 2 AND 4194304 AND jsonb_typeof(before_json::jsonb) = 'array'
                    AND octet_length(target_json) BETWEEN 2 AND 4194304 AND jsonb_typeof(target_json::jsonb) = 'array'
                    AND before_sha256 = encode(sha256(convert_to(before_json,'UTF8')),'hex')
                    AND target_sha256 = encode(sha256(convert_to(target_json,'UTF8')),'hex')
                    AND octet_length(allocation_json) BETWEEN 2 AND 16384 AND jsonb_typeof(allocation_json::jsonb) = 'array'
                    """);
                table.HasCheckConstraint("ck_website_publication_intent_state", """
                    (version >= 0 AND
                      ((state = 'Queued' AND root_started_at_utc IS NULL AND completed_at_utc IS NULL AND lease_token IS NULL AND lease_expires_at_utc IS NULL)
                       OR (state IN ('Executing','Unknown') AND root_started_at_utc >= created_at_utc AND completed_at_utc IS NULL AND lease_token IS NOT NULL AND lease_expires_at_utc > root_started_at_utc)
                       OR (state IN ('Applied','Restored') AND root_started_at_utc >= created_at_utc AND completed_at_utc >= root_started_at_utc AND lease_token IS NOT NULL)
                       OR (state = 'Cancelled' AND root_started_at_utc IS NULL AND completed_at_utc >= created_at_utc AND lease_token IS NULL))) IS TRUE
                    """);
                table.HasCheckConstraint("ck_website_publication_evidence", """
                    ((evidence_json IS NULL AND evidence_sha256 IS NULL AND state IN ('Queued','Executing','Cancelled')) OR
                    (octet_length(evidence_json) BETWEEN 2 AND 16384 AND jsonb_typeof(evidence_json::jsonb) = 'object'
                      AND evidence_sha256 = encode(sha256(convert_to(evidence_json,'UTF8')),'hex') AND state IN ('Unknown','Applied','Restored'))) IS TRUE
                    """);
            });
            entity.HasKey(row => row.Id); entity.Property(row => row.Id).ValueGeneratedNever();
            entity.Property(row => row.ActorSubject).HasMaxLength(256).UseCollation("C");
            entity.Property(row => row.LoginBinding).HasMaxLength(64).UseCollation("C"); entity.Property(row => row.TraceId).HasMaxLength(128);
            entity.Property(row => row.Action).HasMaxLength(16); entity.Property(row => row.State).HasMaxLength(16);
            entity.Property(row => row.HostResourceId).HasMaxLength(96).UseCollation("C"); entity.Property(row => row.ContentRootId).HasMaxLength(96).UseCollation("C");
            entity.Property(row => row.RuntimeInstanceId).HasMaxLength(64); entity.Property(row => row.TopologySha256).HasMaxLength(64);
            entity.Property(row => row.RequestSha256).HasMaxLength(64); entity.Property(row => row.BeforeSha256).HasMaxLength(64);
            entity.Property(row => row.TargetSha256).HasMaxLength(64); entity.Property(row => row.EvidenceSha256).HasMaxLength(64);
            entity.Property(row => row.PreviousGeneration).HasMaxLength(64); entity.Property(row => row.TargetGeneration).HasMaxLength(64);
            entity.Property(row => row.ResultCode).HasMaxLength(96); entity.Property(row => row.Version).IsConcurrencyToken();
            entity.Property(row => row.BeforeJson).HasColumnType("text"); entity.Property(row => row.TargetJson).HasColumnType("text");
            entity.Property(row => row.AllocationJson).HasColumnType("text"); entity.Property(row => row.EvidenceJson).HasColumnType("text");
            entity.HasIndex(row => new { row.ActorSubject, row.IdempotencyKey }).IsUnique();
            entity.HasIndex(row => row.SiteId); entity.HasIndex(row => new { row.State, row.CreatedAtUtc });
            entity.HasOne<WebsiteDraftRecord>().WithMany().HasForeignKey(row => row.SiteId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<WebsiteDraftRevision>().WithMany().HasForeignKey(row => row.DraftRevisionId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<OperationJob>().WithOne().HasForeignKey<WebsitePublicationIntent>(row => row.Id).OnDelete(DeleteBehavior.Restrict);
        });
        modelBuilder.Entity<WebsitePublishedSite>(entity =>
        {
            entity.ToTable("website_published_sites", table => table.HasCheckConstraint("ck_website_published_site", "version >= 1 AND host_published_version >= 1"));
            entity.HasKey(row => row.SiteId); entity.Property(row => row.SiteId).ValueGeneratedNever();
            entity.Property(row => row.Version).IsConcurrencyToken();
            entity.HasOne<WebsiteDraftRecord>().WithOne().HasForeignKey<WebsitePublishedSite>(row => row.SiteId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<WebsiteDraftRevision>().WithMany().HasForeignKey(row => row.DraftRevisionId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<WebsitePublicationIntent>().WithMany().HasForeignKey(row => row.LastIntentId).OnDelete(DeleteBehavior.Restrict);
        });
        modelBuilder.Entity<WebsitePublicationEvent>(entity =>
        {
            entity.ToTable("website_publication_events", table => table.HasCheckConstraint("ck_website_publication_event", "sequence >= 0 AND request_sha256 ~ '^[a-f0-9]{64}$' AND (evidence_sha256 IS NULL OR evidence_sha256 ~ '^[a-f0-9]{64}$')"));
            entity.HasKey(row => new { row.IntentId, row.Sequence }); entity.Property(row => row.Sequence).ValueGeneratedNever();
            entity.Property(row => row.State).HasMaxLength(16); entity.Property(row => row.MessageCode).HasMaxLength(96);
            entity.Property(row => row.RequestSha256).HasMaxLength(64); entity.Property(row => row.EvidenceSha256).HasMaxLength(64);
            entity.HasOne<WebsitePublicationIntent>().WithMany().HasForeignKey(row => row.IntentId).OnDelete(DeleteBehavior.Restrict);
        });
    }
}
