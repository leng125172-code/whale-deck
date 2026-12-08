using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace WhaleDeck.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class DevelopmentWorkspacePipelines : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "development_workspace_pipelines",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                workspace_json = table.Column<string>(type: "jsonb", nullable: false),
                login_binding = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                available_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                finished_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_development_workspace_pipelines", x => x.id);
                table.ForeignKey(
                    name: "FK_development_workspace_pipelines_development_workspaces_work~",
                    column: x => x.workspace_id,
                    principalTable: "development_workspaces",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_development_workspace_pipelines_operation_jobs_id",
                    column: x => x.id,
                    principalTable: "operation_jobs",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "development_workspace_pipeline_steps",
            columns: table => new
            {
                pipeline_id = table.Column<Guid>(type: "uuid", nullable: false),
                key = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                position = table.Column<int>(type: "integer", nullable: false),
                runtime = table.Column<string>(type: "character varying(48)", maxLength: 48, nullable: false),
                task = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                depends_on = table.Column<string[]>(type: "text[]", nullable: false),
                features_json = table.Column<string>(type: "jsonb", nullable: false),
                run_id = table.Column<Guid>(type: "uuid", nullable: true),
                skip_reason = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                skipped_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_development_workspace_pipeline_steps", x => new { x.pipeline_id, x.key });
                table.CheckConstraint("ck_workspace_pipeline_step_position", "position BETWEEN 0 AND 15");
                table.CheckConstraint("ck_workspace_pipeline_step_resolution", "(skip_reason IS NULL) = (skipped_at_utc IS NULL) AND (run_id IS NULL OR skip_reason IS NULL)");
                table.ForeignKey(
                    name: "FK_development_workspace_pipeline_steps_development_workspace_~",
                    column: x => x.pipeline_id,
                    principalTable: "development_workspace_pipelines",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_development_workspace_pipeline_steps_development_workspace~1",
                    column: x => x.run_id,
                    principalTable: "development_workspace_runs",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_development_workspace_pipeline_steps_pipeline_id_position",
            table: "development_workspace_pipeline_steps",
            columns: ["pipeline_id", "position"],
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_development_workspace_pipeline_steps_run_id",
            table: "development_workspace_pipeline_steps",
            column: "run_id",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_development_workspace_pipelines_available_at_utc_id",
            table: "development_workspace_pipelines",
            columns: ["available_at_utc", "id"],
            filter: "finished_at_utc IS NULL");

        migrationBuilder.CreateIndex(
            name: "uq_workspace_pipeline_pending",
            table: "development_workspace_pipelines",
            column: "workspace_id",
            unique: true,
            filter: "finished_at_utc IS NULL");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            LOCK TABLE development_workspace_pipelines, development_workspace_pipeline_steps IN ACCESS EXCLUSIVE MODE;
            DO $$
            BEGIN
                IF EXISTS (SELECT 1 FROM development_workspace_pipelines) THEN
                    RAISE EXCEPTION 'workspace_pipeline_history_present';
                END IF;
            END $$;
            """);

        migrationBuilder.DropTable(
            name: "development_workspace_pipeline_steps");

        migrationBuilder.DropTable(
            name: "development_workspace_pipelines");
    }
}
