using Microsoft.EntityFrameworkCore;
using WhaleDeck.Domain.Entities;

namespace WhaleDeck.Infrastructure.Persistence;

public sealed partial class PlatformDbContext
{
    private static void ConfigureWebsiteAcme(ModelBuilder builder)
    {
        builder.Entity<WebsiteAcmeAccountRecord>(entity =>
        {
            entity.ToTable("website_acme_accounts", table => table.HasCheckConstraint("ck_acme_account", """
                length(btrim(owner_subject)) > 0 AND length(btrim(authority)) > 0
                AND octet_length(protected_key) BETWEEN 1 AND 4096
                """));
            entity.HasKey(row => new { row.OwnerSubject, row.Authority });
            entity.Property(row => row.OwnerSubject).HasMaxLength(256).UseCollation("C");
            entity.Property(row => row.Authority).HasMaxLength(256).UseCollation("C");
        });
        builder.Entity<WebsiteAcmeOrderRecord>(entity =>
        {
            entity.ToTable("website_acme_orders", table =>
            {
                table.HasCheckConstraint("ck_acme_order", """
                    id <> '00000000-0000-0000-0000-000000000000'::uuid AND certificate_id <> '00000000-0000-0000-0000-000000000000'::uuid
                    AND request_sha256 ~ '^[a-f0-9]{64}$' AND updated_at_utc >= created_at_utc
                    AND octet_length(protected_request) BETWEEN 1 AND 16384
                    AND (protected_key IS NULL OR octet_length(protected_key) BETWEEN 1 AND 4096)
                    AND (protected_order IS NULL OR octet_length(protected_order) BETWEEN 1 AND 16384)
                    AND (protected_chain IS NULL OR octet_length(protected_chain) BETWEEN 1 AND 1100000)
                    """);
                table.HasCheckConstraint("ck_acme_verification", """
                    (protected_verification IS NULL OR
                     (state='Ordered' AND NOT verification_failed AND octet_length(protected_verification) BETWEEN 1 AND 8192))
                    AND (NOT verification_failed OR (state='Ordered' AND lease IS NULL))
                    """);
                table.HasCheckConstraint("ck_acme_state", """
                    (state IN ('Stored','Closed') AND protected_key IS NULL AND protected_order IS NULL AND protected_chain IS NULL
                     OR protected_key IS NOT NULL AND ((state='Submitting' AND protected_order IS NULL AND protected_chain IS NULL)
                    OR (state IN ('Ordered','ReceiptPending') AND protected_order IS NOT NULL AND protected_chain IS NULL)
                    OR (state='Issued' AND protected_order IS NOT NULL AND protected_chain IS NOT NULL)))
                    AND ((lease IS NULL AND lease_until_utc IS NULL) OR
                         (state='Ordered' AND lease IS NOT NULL AND lease_until_utc IS NOT NULL AND lease_until_utc > updated_at_utc))
                    """);
            });
            entity.HasKey(row => new { row.OwnerSubject, row.Id });
            entity.Property(row => row.OwnerSubject).HasMaxLength(256).UseCollation("C");
            entity.Property(row => row.Authority).HasMaxLength(256).UseCollation("C");
            entity.Property(row => row.State).HasMaxLength(16);
            entity.Property(row => row.RequestSha256).HasMaxLength(64).UseCollation("C");
            entity.HasOne<WebsiteAcmeAccountRecord>().WithMany().HasForeignKey(row => new { row.OwnerSubject, row.Authority })
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasIndex(row => new { row.UpdatedAtUtc, row.Id }).HasFilter("protected_verification IS NOT NULL");
            entity.HasIndex(row => new { row.OwnerSubject, row.CertificateId }).IsUnique().HasFilter("state NOT IN ('Issued','Stored','Closed')");
        });
        builder.Entity<WebsiteAcmeRenewalRecord>(entity =>
        {
            entity.ToTable("website_acme_renewals", table => table.HasCheckConstraint("ck_acme_renewal", """
                revision > 0 AND certificate_version > 0
                AND ((state = 'Scheduled' AND due_at_utc IS NOT NULL AND protected_grant IS NOT NULL
                      AND octet_length(protected_grant) BETWEEN 1 AND 16384)
                    OR (state IN ('Disabled','Paused') AND due_at_utc IS NULL AND protected_grant IS NULL AND lease IS NULL))
                AND ((lease IS NULL AND lease_until_utc IS NULL) OR (lease IS NOT NULL AND lease_until_utc IS NOT NULL))
                """));
            entity.HasKey(row => row.CertificateId);
            entity.Property(row => row.CertificateId).ValueGeneratedNever();
            entity.Property(row => row.OwnerSubject).HasMaxLength(256).UseCollation("C");
            entity.Property(row => row.State).HasMaxLength(16);
            entity.Property(row => row.Revision).IsConcurrencyToken();
            entity.HasOne<WebsiteAcmeOrderRecord>().WithMany().HasForeignKey(row => new { row.OwnerSubject, row.SourceOrderId })
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<WebsiteCertificateRecord>().WithMany().HasForeignKey(row => row.CertificateId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasIndex(row => new { row.DueAtUtc, row.CertificateId }).HasFilter("due_at_utc IS NOT NULL");
        });
    }
}
