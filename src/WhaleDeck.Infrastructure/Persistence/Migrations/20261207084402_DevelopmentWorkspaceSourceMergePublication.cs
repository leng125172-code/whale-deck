using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace WhaleDeck.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class DevelopmentWorkspaceSourceMergePublication : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropCheckConstraint(
            name: "ck_workspace_source_update",
            table: "development_workspace_source_imports");

        migrationBuilder.AddColumn<string>(
            name: "merge_json",
            table: "development_workspace_source_imports",
            type: "jsonb",
            nullable: true);

        migrationBuilder.AddCheckConstraint(
            name: "ck_workspace_source_merge",
            table: "development_workspace_source_imports",
            sql: "(merge_json IS NULL AND conflict_resolution IS DISTINCT FROM 'selective-merge')\nOR (conflict_resolution IS NOT DISTINCT FROM 'selective-merge' AND (\n    jsonb_typeof(merge_json) = 'object' AND merge_json->>'mergeSha256' ~ '^[a-f0-9]{64}$'\n    AND CASE WHEN jsonb_typeof(merge_json->'keepLocal') = 'array'\n        THEN jsonb_array_length(merge_json->'keepLocal') BETWEEN 1 AND 32 ELSE false END\n) IS TRUE)");

        migrationBuilder.AddCheckConstraint(
            name: "ck_workspace_source_update",
            table: "development_workspace_source_imports",
            sql: "(previous_import_id IS NULL AND update_json IS NULL AND conflict_resolution IS NULL)\nOR (previous_import_id IS NOT NULL AND previous_import_id <> id AND git_repository_id IS NOT NULL\n    AND ((plan_sha256 IS NULL AND update_json IS NULL)\n        OR (plan_sha256 IS NOT NULL AND update_json IS NOT NULL AND jsonb_typeof(update_json) = 'object'))\n    AND ((conflict_resolution IS NULL AND state NOT IN ('Publishing','Published'))\n        OR (conflict_resolution IS NOT NULL AND conflict_resolution IN ('clean-only','retain-and-replace','selective-merge')\n            AND plan_sha256 IS NOT NULL AND state IN ('Publishing','Published','Canceling','Canceled','Failed'))))");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DO $$
            BEGIN
                IF EXISTS (SELECT 1 FROM development_workspace_source_imports WHERE merge_json IS NOT NULL) THEN
                    RAISE EXCEPTION 'workspace_source_merge_history_present';
                END IF;
            END $$;
            """);
        migrationBuilder.DropCheckConstraint(
            name: "ck_workspace_source_merge",
            table: "development_workspace_source_imports");

        migrationBuilder.DropCheckConstraint(
            name: "ck_workspace_source_update",
            table: "development_workspace_source_imports");

        migrationBuilder.DropColumn(
            name: "merge_json",
            table: "development_workspace_source_imports");

        migrationBuilder.AddCheckConstraint(
            name: "ck_workspace_source_update",
            table: "development_workspace_source_imports",
            sql: "(previous_import_id IS NULL AND update_json IS NULL AND conflict_resolution IS NULL)\nOR (previous_import_id IS NOT NULL AND previous_import_id <> id AND git_repository_id IS NOT NULL\n    AND ((plan_sha256 IS NULL AND update_json IS NULL)\n        OR (plan_sha256 IS NOT NULL AND update_json IS NOT NULL AND jsonb_typeof(update_json) = 'object'))\n    AND ((conflict_resolution IS NULL AND state NOT IN ('Publishing','Published'))\n        OR (conflict_resolution IS NOT NULL AND conflict_resolution IN ('clean-only','retain-and-replace')\n            AND plan_sha256 IS NOT NULL AND state IN ('Publishing','Published','Canceling','Canceled','Failed'))))");
    }
}
