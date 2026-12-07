using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace WhaleDeck.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class DevelopmentWorkspaceSharedBudget : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(
            name: "use_shared_budget",
            table: "development_workspace_runs",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        // A supported downgrade preserves the dispatch mode in the run snapshot.
        migrationBuilder.Sql("""
            UPDATE development_workspace_runs
            SET use_shared_budget = TRUE
            WHERE snapshot_json #> '{command,useSharedBudget}' = 'true'::jsonb
            """);

        migrationBuilder.CreateIndex(
            name: "uq_workspace_run_pending_ide",
            table: "development_workspace_runs",
            column: "workspace_id",
            unique: true,
            filter: "finished_at_utc IS NULL AND (NOT use_shared_budget OR (runtime = 'code-server' AND task = 'ide'))");

        migrationBuilder.CreateIndex(
            name: "uq_workspace_run_pending_task",
            table: "development_workspace_runs",
            column: "workspace_id",
            unique: true,
            filter: "finished_at_utc IS NULL AND (NOT use_shared_budget OR NOT (runtime = 'code-server' AND task = 'ide'))");

        migrationBuilder.DropIndex(
            name: "uq_workspace_run_pending",
            table: "development_workspace_runs");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            LOCK TABLE development_workspace_runs IN ACCESS EXCLUSIVE MODE;
            DO $$
            BEGIN
                IF EXISTS (
                    SELECT 1 FROM development_workspace_runs
                    WHERE finished_at_utc IS NULL
                    GROUP BY workspace_id HAVING COUNT(*) > 1
                ) THEN
                    RAISE EXCEPTION 'workspace_parallel_runs_active';
                END IF;
            END $$;
            """);

        migrationBuilder.DropIndex(
            name: "uq_workspace_run_pending_ide",
            table: "development_workspace_runs");

        migrationBuilder.DropIndex(
            name: "uq_workspace_run_pending_task",
            table: "development_workspace_runs");

        migrationBuilder.DropColumn(
            name: "use_shared_budget",
            table: "development_workspace_runs");

        migrationBuilder.CreateIndex(
            name: "uq_workspace_run_pending",
            table: "development_workspace_runs",
            column: "workspace_id",
            unique: true,
            filter: "finished_at_utc IS NULL");
    }
}
