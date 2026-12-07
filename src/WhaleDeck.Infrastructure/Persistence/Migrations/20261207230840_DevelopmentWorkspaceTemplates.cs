using Microsoft.EntityFrameworkCore.Migrations;

namespace WhaleDeck.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class DevelopmentWorkspaceTemplates : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "template_key",
            table: "development_workspaces",
            type: "character varying(48)",
            maxLength: 48,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "template_sha256",
            table: "development_workspaces",
            type: "character varying(64)",
            maxLength: 64,
            nullable: true);

        migrationBuilder.AddCheckConstraint(
            name: "ck_development_workspace_template",
            table: "development_workspaces",
            sql: "(template_key IS NULL AND template_sha256 IS NULL) OR\n(template_key ~ '^[a-z0-9]+(-[a-z0-9]+)*$' AND template_sha256 ~ '^[a-f0-9]{64}$') IS TRUE");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            LOCK TABLE development_workspaces IN ACCESS EXCLUSIVE MODE;
            DO $$
            BEGIN
                IF EXISTS (SELECT 1 FROM development_workspaces WHERE template_key IS NOT NULL) THEN
                    RAISE EXCEPTION 'workspace_template_history_present';
                END IF;
            END $$;
            """);

        migrationBuilder.DropCheckConstraint(
            name: "ck_development_workspace_template",
            table: "development_workspaces");

        migrationBuilder.DropColumn(
            name: "template_key",
            table: "development_workspaces");

        migrationBuilder.DropColumn(
            name: "template_sha256",
            table: "development_workspaces");
    }
}
