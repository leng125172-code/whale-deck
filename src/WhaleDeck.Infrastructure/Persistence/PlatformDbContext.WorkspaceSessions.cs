using Microsoft.EntityFrameworkCore;
using WhaleDeck.Domain.Entities;

namespace WhaleDeck.Infrastructure.Persistence;

public sealed partial class PlatformDbContext
{
    public DbSet<WorkspaceSessionRecord> WorkspaceSessions => Set<WorkspaceSessionRecord>();

    private static void ConfigureWorkspaceSessions(ModelBuilder model)
    {
        model.Entity<WorkspaceSessionRecord>(entity =>
        {
            entity.ToTable("development_workspace_sessions", table =>
            {
                table.HasCheckConstraint("ck_workspace_session_binding", """
                    kind IN ('ide','terminal','debug','preview') AND (kind <> 'debug' OR run_id IS NOT NULL)
                    AND instance_id <> '00000000-0000-0000-0000-000000000000'
                    AND target_name ~ '^[a-z0-9-]{1,64}$' AND origin ~ '^https?://[^/?#@[:space:]]+$'
                    AND login_binding ~ '^[A-Fa-f0-9]{64}$' AND grant_sha256 ~ '^[a-f0-9]{64}$'
                    AND environment_sha256 ~ '^[a-f0-9]{64}$' AND workspace_version > 0 AND lifecycle_version > 0
                    """);
                table.HasCheckConstraint("ck_workspace_session_state", """
                    grant_expires_at_utc > created_at_utc AND grant_expires_at_utc <= expires_at_utc
                    AND (claimed_at_utc IS NULL OR claimed_at_utc >= created_at_utc AND claimed_at_utc < grant_expires_at_utc)
                    AND (closed_at_utc IS NULL OR closed_at_utc >= COALESCE(claimed_at_utc, created_at_utc))
                    AND (
                        (state = 'Issued' AND claimed_at_utc IS NULL AND lease_until_utc IS NULL AND closed_at_utc IS NULL AND close_code IS NULL)
                        OR (state = 'Active' AND claimed_at_utc IS NOT NULL AND lease_until_utc IS NOT NULL
                            AND lease_until_utc > claimed_at_utc AND lease_until_utc <= expires_at_utc
                            AND closed_at_utc IS NULL AND close_code IS NULL)
                        OR (state = 'Closed' AND lease_until_utc IS NULL AND closed_at_utc IS NOT NULL
                            AND close_code IS NOT NULL AND close_code IN
                                ('WORKSPACE_SESSION_CLOSED','WORKSPACE_SESSION_DISCONNECTED','WORKSPACE_SESSION_REVOKED'))
                    )
                    """);
            });
            entity.HasKey(row => row.Id);
            entity.Property(row => row.Id).ValueGeneratedNever();
            entity.Property(row => row.TargetName).HasMaxLength(64);
            entity.Property(row => row.Kind).HasMaxLength(12);
            entity.Property(row => row.Origin).HasMaxLength(300);
            entity.Property(row => row.ActorSubject).HasMaxLength(256);
            entity.Property(row => row.LoginBinding).HasMaxLength(64);
            entity.Property(row => row.GrantSha256).HasMaxLength(64);
            entity.Property(row => row.EnvironmentSha256).HasMaxLength(64);
            entity.Property(row => row.State).HasMaxLength(8);
            entity.Property(row => row.CloseCode).HasMaxLength(40);
            entity.HasOne<DevelopmentWorkspaceRecord>().WithMany().HasForeignKey(row => row.WorkspaceId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<WorkspaceRunIntent>().WithMany().HasForeignKey(row => row.RunId).OnDelete(DeleteBehavior.Restrict);
            entity.HasIndex(row => new { row.WorkspaceId, row.State }).HasFilter("closed_at_utc IS NULL");
            entity.HasIndex(row => new { row.ActorSubject, row.State }).HasFilter("closed_at_utc IS NULL");
        });
    }
}
