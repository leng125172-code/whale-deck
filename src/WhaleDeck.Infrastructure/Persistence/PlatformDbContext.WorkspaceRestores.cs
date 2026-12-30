using Microsoft.EntityFrameworkCore;
using WhaleDeck.Domain.Entities;

namespace WhaleDeck.Infrastructure.Persistence;

public sealed partial class PlatformDbContext
{
    public DbSet<WorkspaceRestoreIntent> WorkspaceRestoreIntents => Set<WorkspaceRestoreIntent>();

    private static void ConfigureWorkspaceRestores(ModelBuilder builder)
    {
        builder.Entity<WorkspaceRestoreIntent>(entity =>
        {
            entity.ToTable("development_workspace_restores", table =>
            {
                table.HasCheckConstraint("ck_workspace_restore_identity", "id <> archive_id AND id <> verification_id");
                table.HasCheckConstraint("ck_workspace_restore_phase",
                    "phase IN ('Submit','Run','Interrupted','Recover','Succeeded','Cancel','Cleanup','Release','Released')");
                table.HasCheckConstraint("ck_workspace_restore_receipt",
                    "(phase = 'Submit' AND request_sha256 IS NULL AND submission_sha256 IS NULL) OR " +
                    "(phase <> 'Submit' AND request_sha256 IS NOT NULL AND submission_sha256 IS NOT NULL " +
                    "AND request_sha256 ~ '^[a-f0-9]{64}$' AND submission_sha256 ~ '^[a-f0-9]{64}$')");
                table.HasCheckConstraint("ck_workspace_restore_lease",
                    "(lease IS NULL) = (lease_until_utc IS NULL) AND " +
                    "(lease IS NULL OR (NOT authorization_required AND phase NOT IN ('Interrupted','Succeeded','Released')))");
                table.HasCheckConstraint("ck_workspace_restore_finished",
                    "(phase = 'Released') = (finished_at_utc IS NOT NULL) AND (finished_at_utc IS NULL OR NOT authorization_required)");
            });
            entity.HasKey(row => row.Id);
            entity.Property(row => row.Id).ValueGeneratedNever();
            entity.Property(row => row.ExecutionSubject).HasMaxLength(256);
            entity.Property(row => row.LoginBinding).HasMaxLength(64);
            entity.Property(row => row.Phase).HasMaxLength(16);
            entity.Property(row => row.RequestSha256).HasMaxLength(64);
            entity.Property(row => row.SubmissionSha256).HasMaxLength(64);
            entity.HasOne<OperationJob>().WithOne().HasForeignKey<WorkspaceRestoreIntent>(row => row.Id).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<DevelopmentWorkspaceRecord>().WithMany().HasForeignKey(row => row.WorkspaceId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<WorkspaceArchiveIntent>().WithMany().HasForeignKey(row => row.ArchiveId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<WorkspaceArchiveStep>().WithMany().HasForeignKey(row => row.VerificationId).OnDelete(DeleteBehavior.Restrict);
            entity.HasIndex(row => row.WorkspaceId).IsUnique().HasFilter("finished_at_utc IS NULL");
            entity.HasIndex(row => new { row.AvailableAtUtc, row.Id })
                .HasFilter("finished_at_utc IS NULL AND NOT authorization_required AND phase NOT IN ('Interrupted','Succeeded')");
        });
    }
}
