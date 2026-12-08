using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace WhaleDeck.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class WorkspaceParallelPipelineSteps : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "uq_workspace_run_pending_task",
            table: "development_workspace_runs");

        migrationBuilder.AddColumn<int>(
            name: "parallel_slot",
            table: "development_workspace_runs",
            type: "integer",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.AddColumn<bool>(
            name: "isolated_parallel",
            table: "development_workspace_pipelines",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.CreateIndex(
            name: "uq_workspace_run_pending_branch2",
            table: "development_workspace_runs",
            column: "workspace_id",
            unique: true,
            filter: "finished_at_utc IS NULL AND (NOT use_shared_budget OR NOT (runtime = 'code-server' AND task = 'ide')) AND parallel_slot IN (0, 2)");

        migrationBuilder.CreateIndex(
            name: "uq_workspace_run_pending_task",
            table: "development_workspace_runs",
            column: "workspace_id",
            unique: true,
            filter: "finished_at_utc IS NULL AND (NOT use_shared_budget OR NOT (runtime = 'code-server' AND task = 'ide')) AND parallel_slot IN (0, 1)");

        migrationBuilder.AddCheckConstraint(
            name: "ck_workspace_run_parallel_slot",
            table: "development_workspace_runs",
            sql: "parallel_slot BETWEEN 0 AND 2 AND (parallel_slot = 0 OR (use_shared_budget AND\n    ((runtime = 'dotnet' AND task IN ('build', 'test')) OR (runtime IN ('node', 'python') AND task = 'test'))))");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            LOCK TABLE development_workspace_pipelines, development_workspace_runs IN ACCESS EXCLUSIVE MODE;
            DO $$
            BEGIN
                IF EXISTS (SELECT 1 FROM development_workspace_pipelines WHERE isolated_parallel) OR
                   EXISTS (SELECT 1 FROM development_workspace_runs WHERE parallel_slot <> 0) THEN
                    RAISE EXCEPTION 'workspace_parallel_pipeline_history_present';
                END IF;
            END $$;
            """);

        migrationBuilder.DropIndex(
            name: "uq_workspace_run_pending_branch2",
            table: "development_workspace_runs");

        migrationBuilder.DropIndex(
            name: "uq_workspace_run_pending_task",
            table: "development_workspace_runs");

        migrationBuilder.DropCheckConstraint(
            name: "ck_workspace_run_parallel_slot",
            table: "development_workspace_runs");

        migrationBuilder.DropColumn(
            name: "parallel_slot",
            table: "development_workspace_runs");

        migrationBuilder.DropColumn(
            name: "isolated_parallel",
            table: "development_workspace_pipelines");

        migrationBuilder.CreateIndex(
            name: "uq_workspace_run_pending_task",
            table: "development_workspace_runs",
            column: "workspace_id",
            unique: true,
            filter: "finished_at_utc IS NULL AND (NOT use_shared_budget OR NOT (runtime = 'code-server' AND task = 'ide'))");
    }
}
