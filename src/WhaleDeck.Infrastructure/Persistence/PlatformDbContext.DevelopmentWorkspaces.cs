using Microsoft.EntityFrameworkCore;
using WhaleDeck.Domain.Entities;

namespace WhaleDeck.Infrastructure.Persistence;

public sealed partial class PlatformDbContext
{
    public DbSet<DevelopmentWorkspaceRecord> DevelopmentWorkspaces => Set<DevelopmentWorkspaceRecord>();
    public DbSet<WorkspaceRunIntent> WorkspaceRunIntents => Set<WorkspaceRunIntent>();
    public DbSet<WorkspacePipelineIntent> WorkspacePipelineIntents => Set<WorkspacePipelineIntent>();
    public DbSet<WorkspacePipelineStep> WorkspacePipelineSteps => Set<WorkspacePipelineStep>();

    private static void ConfigureDevelopmentWorkspaces(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<WorkspacePipelineIntent>(entity =>
        {
            entity.ToTable("development_workspace_pipelines");
            entity.Property(row => row.IsolatedParallel).HasDefaultValue(false);
            entity.HasKey(row => row.Id);
            entity.Property(row => row.Id).ValueGeneratedNever();
            entity.Property(row => row.WorkspaceJson).HasColumnType("jsonb");
            entity.Property(row => row.LoginBinding).HasMaxLength(64);
            entity.HasOne<OperationJob>().WithOne().HasForeignKey<WorkspacePipelineIntent>(row => row.Id).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<DevelopmentWorkspaceRecord>().WithMany().HasForeignKey(row => row.WorkspaceId).OnDelete(DeleteBehavior.Restrict);
            entity.HasIndex(row => row.WorkspaceId, "uq_workspace_pipeline_pending").IsUnique().HasFilter("finished_at_utc IS NULL");
            entity.HasIndex(row => new { row.AvailableAtUtc, row.Id }).HasFilter("finished_at_utc IS NULL");
        });
        modelBuilder.Entity<WorkspacePipelineStep>(entity =>
        {
            entity.ToTable("development_workspace_pipeline_steps", table =>
            {
                table.HasCheckConstraint("ck_workspace_pipeline_step_position", "position BETWEEN 0 AND 15");
                table.HasCheckConstraint("ck_workspace_pipeline_step_resolution",
                    "(skip_reason IS NULL) = (skipped_at_utc IS NULL) AND (run_id IS NULL OR skip_reason IS NULL)");
            });
            entity.HasKey(row => new { row.PipelineId, row.Key });
            entity.HasIndex(row => new { row.PipelineId, row.Position }).IsUnique();
            entity.HasIndex(row => row.RunId).IsUnique();
            entity.Property(row => row.Key).HasMaxLength(32);
            entity.Property(row => row.Runtime).HasMaxLength(48);
            entity.Property(row => row.Task).HasMaxLength(24);
            entity.Property(row => row.SkipReason).HasMaxLength(32);
            entity.Property(row => row.FeaturesJson).HasColumnType("jsonb");
            entity.HasOne<WorkspacePipelineIntent>().WithMany().HasForeignKey(row => row.PipelineId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<WorkspaceRunIntent>().WithOne().HasForeignKey<WorkspacePipelineStep>(row => row.RunId).OnDelete(DeleteBehavior.Restrict);
        });
        modelBuilder.Entity<WorkspaceRunIntent>(entity =>
        {
            entity.ToTable("development_workspace_runs", table =>
            {
                table.HasCheckConstraint("ck_workspace_run_lease",
                    "(lease IS NULL) = (lease_until_utc IS NULL) AND (finished_at_utc IS NULL OR lease IS NULL OR report_stage IN ('Collect', 'Retire')) IS TRUE");
                table.HasCheckConstraint("ck_workspace_run_parallel_slot", """
                    parallel_slot BETWEEN 0 AND 2 AND (parallel_slot = 0 OR (use_shared_budget AND
                        ((runtime = 'dotnet' AND task IN ('build', 'test')) OR (runtime IN ('node', 'python') AND task = 'test'))))
                    """);
                table.HasCheckConstraint("ck_workspace_run_report_stage",
                    "report_stage IS NULL OR (finished_at_utc IS NOT NULL AND report_stage IN ('Collect', 'Retire', 'Complete', 'Attention'))");
            });
            entity.HasKey(row => row.Id);
            entity.Property(row => row.Id).ValueGeneratedNever();
            entity.Property(row => row.Runtime).HasMaxLength(48);
            entity.Property(row => row.Task).HasMaxLength(24);
            entity.Property(row => row.LoginBinding).HasMaxLength(64);
            entity.Property(row => row.SnapshotJson).HasColumnType("jsonb");
            entity.Property(row => row.ReportStage).HasMaxLength(12);
            entity.HasOne<OperationJob>().WithOne().HasForeignKey<WorkspaceRunIntent>(row => row.Id).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<DevelopmentWorkspaceRecord>().WithMany().HasForeignKey(row => row.WorkspaceId).OnDelete(DeleteBehavior.Restrict);
            entity.Property(row => row.UseSharedBudget).HasDefaultValue(false);
            entity.Property(row => row.ParallelSlot).HasDefaultValue(0);
            // Legacy exclusive runs occupy every slot. An ordinary task occupies both task slots.
            entity.HasIndex(row => row.WorkspaceId, "uq_workspace_run_pending_ide").IsUnique()
                .HasFilter("finished_at_utc IS NULL AND (NOT use_shared_budget OR (runtime = 'code-server' AND task = 'ide'))");
            entity.HasIndex(row => row.WorkspaceId, "uq_workspace_run_pending_task").IsUnique()
                .HasFilter("finished_at_utc IS NULL AND (NOT use_shared_budget OR NOT (runtime = 'code-server' AND task = 'ide')) AND parallel_slot IN (0, 1)");
            entity.HasIndex(row => row.WorkspaceId, "uq_workspace_run_pending_branch2").IsUnique()
                .HasFilter("finished_at_utc IS NULL AND (NOT use_shared_budget OR NOT (runtime = 'code-server' AND task = 'ide')) AND parallel_slot IN (0, 2)");
            entity.HasIndex(row => new { row.AvailableAtUtc, row.Id }).HasFilter("finished_at_utc IS NULL");
            entity.HasIndex(row => new { row.ReportStage, row.AvailableAtUtc, row.Id })
                .HasFilter("report_stage IN ('Collect', 'Retire')");
        });
        modelBuilder.Entity<DevelopmentWorkspaceRecord>(entity =>
        {
            entity.ToTable("development_workspaces", table =>
            {
                table.HasCheckConstraint("ck_development_workspace_shape",
                    "cpu_millis >= 100 AND memory_mi_b >= 128 AND disk_mi_b >= 256");
                table.HasCheckConstraint("ck_development_workspace_lifecycle", """
                    lifecycle_version >= 1 AND
                    (CASE lifecycle_state
                        WHEN 'Active' THEN lifecycle_version % 2 = 1
                        WHEN 'Stopping' THEN lifecycle_version % 2 = 0 AND state = 'StorageAllocated'
                        WHEN 'Stopped' THEN lifecycle_version % 2 = 0 AND state = 'StorageAllocated'
                        WHEN 'Retiring' THEN lifecycle_version % 2 = 0 AND state = 'StorageAllocated'
                        WHEN 'Retired' THEN lifecycle_version % 2 = 0 AND state = 'StorageAllocated'
                        WHEN 'Resuming' THEN lifecycle_version >= 3 AND lifecycle_version % 2 = 1 AND state = 'StorageAllocated'
                        ELSE FALSE END) IS TRUE
                    """);
                table.HasCheckConstraint("ck_development_workspace_storage_state", """
                    (CASE state
                        WHEN 'Registered' THEN version = 1 AND storage_plan_sha256 IS NULL
                            AND storage_allocation_started_at_utc IS NULL AND storage_allocated_at_utc IS NULL
                        WHEN 'StorageAllocating' THEN version = 2 AND storage_plan_sha256 ~ '^[a-f0-9]{64}$'
                            AND storage_allocation_started_at_utc >= created_at_utc AND storage_allocated_at_utc IS NULL
                        WHEN 'StorageAllocated' THEN version = 3 AND storage_plan_sha256 ~ '^[a-f0-9]{64}$'
                            AND storage_allocation_started_at_utc >= created_at_utc
                            AND storage_allocated_at_utc >= storage_allocation_started_at_utc
                        ELSE FALSE END) IS TRUE
                    """);
                table.HasCheckConstraint("ck_development_workspace_manifest",
                    "octet_length(environment_json) BETWEEN 1 AND 4096 AND environment_sha256 = encode(sha256(convert_to(environment_json,'UTF8')),'hex') AND request_sha256 ~ '^[a-f0-9]{64}$'");
                table.HasCheckConstraint("ck_development_workspace_template", """
                    (template_key IS NULL AND template_sha256 IS NULL) OR
                    (template_key ~ '^[a-z0-9]+(-[a-z0-9]+)*$' AND template_sha256 ~ '^[a-f0-9]{64}$') IS TRUE
                    """);
            });
            entity.HasKey(row => row.Id);
            entity.Property(row => row.Id).ValueGeneratedNever();
            entity.Property(row => row.Slug).HasMaxLength(48).UseCollation("C");
            entity.Property(row => row.OwnerSubject).HasMaxLength(256);
            entity.Property(row => row.StorageRootId).HasMaxLength(48);
            entity.Property(row => row.State).HasMaxLength(24);
            entity.Property(row => row.LifecycleState).HasMaxLength(16).HasDefaultValue("Active");
            entity.Property(row => row.LifecycleVersion).HasDefaultValue(1L);
            entity.Property(row => row.EnvironmentSha256).HasMaxLength(64);
            entity.Property(row => row.TemplateKey).HasMaxLength(48);
            entity.Property(row => row.TemplateSha256).HasMaxLength(64);
            entity.Property(row => row.RequestSha256).HasMaxLength(64);
            entity.Property(row => row.StoragePlanSha256).HasMaxLength(64);
            entity.HasIndex(row => row.Slug).IsUnique();
            entity.HasIndex(row => new { row.OwnerSubject, row.RegistrationKey }).IsUnique();
            entity.HasIndex(row => new { row.OwnerSubject, row.Slug });
        });
    }
}
