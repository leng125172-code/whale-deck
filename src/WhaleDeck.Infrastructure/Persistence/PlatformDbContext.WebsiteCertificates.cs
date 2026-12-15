using Microsoft.EntityFrameworkCore;
using WhaleDeck.Domain.Entities;

namespace WhaleDeck.Infrastructure.Persistence;

public sealed partial class PlatformDbContext
{
    public DbSet<WebsiteCertificateRecord> WebsiteCertificates => Set<WebsiteCertificateRecord>();
    public DbSet<WebsiteCertificateChange> WebsiteCertificateChanges => Set<WebsiteCertificateChange>();

    private static void ConfigureWebsiteCertificates(ModelBuilder builder)
    {
        builder.Entity<WebsiteCertificateRevocation>(entity =>
        {
            entity.ToTable("website_certificate_revocations", table =>
                table.HasCheckConstraint("ck_website_revocation", "fingerprint ~ '^[a-f0-9]{64}$' AND certificate_version > 0"));
            entity.HasKey(row => new { row.OwnerSubject, row.Fingerprint });
            entity.Property(row => row.OwnerSubject).HasMaxLength(256).UseCollation("C");
            entity.Property(row => row.Fingerprint).HasMaxLength(64).UseCollation("C");
            entity.HasOne<WebsiteCertificateRecord>().WithMany().HasForeignKey(row => new { row.OwnerSubject, row.CertificateId })
                .HasPrincipalKey(row => new { row.OwnerSubject, row.Id }).OnDelete(DeleteBehavior.Restrict);
        });
        builder.Entity<WebsiteCertificateRecord>(entity =>
        {
            entity.ToTable("website_certificates", table =>
            {
                table.HasCheckConstraint("ck_website_certificate_identity", "id <> '00000000-0000-0000-0000-000000000000'::uuid AND length(btrim(owner_subject)) > 0 AND length(btrim(display_name)) > 0 AND version >= 1");
                table.HasCheckConstraint("ck_website_certificate_state", """
                    origin IN ('Imported','SelfSigned','Acme') AND updated_at_utc >= created_at_utc AND
                    ((state = 'Active' AND octet_length(protected_key) BETWEEN 1 AND 32768) OR (state = 'Deleted' AND protected_key IS NULL)) IS TRUE
                    """);
                table.HasCheckConstraint("ck_website_certificate_public", """
                    octet_length(certificate_chain_pem) BETWEEN 1 AND 1048576 AND octet_length(information_json) BETWEEN 1 AND 65536
                    AND jsonb_typeof(information_json::jsonb) = 'object'
                    AND public_sha256 = encode(sha256(convert_to(certificate_chain_pem || E'\n' || information_json,'UTF8')),'hex')
                    """);
            });
            entity.HasKey(row => row.Id); entity.Property(row => row.Id).ValueGeneratedNever();
            entity.HasAlternateKey(row => new { row.OwnerSubject, row.Id });
            entity.Property(row => row.OwnerSubject).HasMaxLength(256).UseCollation("C");
            entity.Property(row => row.DisplayName).HasMaxLength(96);
            entity.Property(row => row.Origin).HasMaxLength(16); entity.Property(row => row.State).HasMaxLength(16);
            entity.Property(row => row.Version).IsConcurrencyToken(); entity.Property(row => row.PublicSha256).HasMaxLength(64);
            entity.HasIndex(row => new { row.OwnerSubject, row.State, row.Id });
        });
        builder.Entity<WebsiteCertificateChange>(entity =>
        {
            entity.ToTable("website_certificate_changes", table =>
            {
                table.HasCheckConstraint("ck_website_certificate_change", """
                    id <> '00000000-0000-0000-0000-000000000000'::uuid AND idempotency_key <> '00000000-0000-0000-0000-000000000000'::uuid
                    AND login_binding ~ '^[a-fA-F0-9]{64}$' AND request_sha256 ~ '^[a-f0-9]{64}$'
                    AND octet_length(snapshot_json) BETWEEN 1 AND 131072 AND jsonb_typeof(snapshot_json::jsonb) = 'object'
                    """);
            });
            entity.HasKey(row => row.Id); entity.Property(row => row.Id).ValueGeneratedNever();
            entity.Property(row => row.OwnerSubject).HasMaxLength(256).UseCollation("C");
            entity.Property(row => row.LoginBinding).HasMaxLength(64); entity.Property(row => row.RequestSha256).HasMaxLength(64);
            entity.HasIndex(row => new { row.OwnerSubject, row.IdempotencyKey }).IsUnique();
            entity.HasOne<WebsiteCertificateRecord>().WithMany().HasForeignKey(row => new { row.OwnerSubject, row.CertificateId })
                .HasPrincipalKey(row => new { row.OwnerSubject, row.Id }).OnDelete(DeleteBehavior.Restrict);
        });
    }
}
