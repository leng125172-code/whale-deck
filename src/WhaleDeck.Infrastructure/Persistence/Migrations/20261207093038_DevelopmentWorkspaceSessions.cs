using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace WhaleDeck.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class DevelopmentWorkspaceSessions : Migration
{
    private static readonly string[] ActorState = ["actor_subject", "state"];
    private static readonly string[] WorkspaceState = ["workspace_id", "state"];

    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "development_workspace_sessions",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                run_id = table.Column<Guid>(type: "uuid", nullable: true),
                instance_id = table.Column<Guid>(type: "uuid", nullable: false),
                target_name = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                kind = table.Column<string>(type: "character varying(12)", maxLength: 12, nullable: false),
                origin = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                actor_subject = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                login_binding = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                grant_sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                environment_sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                workspace_version = table.Column<long>(type: "bigint", nullable: false),
                lifecycle_version = table.Column<long>(type: "bigint", nullable: false),
                state = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: false),
                created_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                grant_expires_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                expires_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                claimed_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                lease_until_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                closed_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                close_code = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_development_workspace_sessions", x => x.id);
                table.CheckConstraint("ck_workspace_session_binding", "kind IN ('ide','terminal','debug','preview') AND (kind <> 'debug' OR run_id IS NOT NULL)\nAND instance_id <> '00000000-0000-0000-0000-000000000000'\nAND target_name ~ '^[a-z0-9-]{1,64}$' AND origin ~ '^https?://[^/?#@[:space:]]+$'\nAND login_binding ~ '^[A-Fa-f0-9]{64}$' AND grant_sha256 ~ '^[a-f0-9]{64}$'\nAND environment_sha256 ~ '^[a-f0-9]{64}$' AND workspace_version > 0 AND lifecycle_version > 0");
                table.CheckConstraint("ck_workspace_session_state", "grant_expires_at_utc > created_at_utc AND grant_expires_at_utc <= expires_at_utc\nAND (claimed_at_utc IS NULL OR claimed_at_utc >= created_at_utc AND claimed_at_utc < grant_expires_at_utc)\nAND (closed_at_utc IS NULL OR closed_at_utc >= COALESCE(claimed_at_utc, created_at_utc))\nAND (\n    (state = 'Issued' AND claimed_at_utc IS NULL AND lease_until_utc IS NULL AND closed_at_utc IS NULL AND close_code IS NULL)\n    OR (state = 'Active' AND claimed_at_utc IS NOT NULL AND lease_until_utc IS NOT NULL\n        AND lease_until_utc > claimed_at_utc AND lease_until_utc <= expires_at_utc\n        AND closed_at_utc IS NULL AND close_code IS NULL)\n    OR (state = 'Closed' AND lease_until_utc IS NULL AND closed_at_utc IS NOT NULL\n        AND close_code IS NOT NULL AND close_code IN\n            ('WORKSPACE_SESSION_CLOSED','WORKSPACE_SESSION_DISCONNECTED','WORKSPACE_SESSION_REVOKED'))\n)");
                table.ForeignKey(
                    name: "FK_development_workspace_sessions_development_workspace_runs_r~",
                    column: x => x.run_id,
                    principalTable: "development_workspace_runs",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_development_workspace_sessions_development_workspaces_works~",
                    column: x => x.workspace_id,
                    principalTable: "development_workspaces",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_development_workspace_sessions_actor_subject_state",
            table: "development_workspace_sessions",
            columns: ActorState,
            filter: "closed_at_utc IS NULL");

        migrationBuilder.CreateIndex(
            name: "IX_development_workspace_sessions_run_id",
            table: "development_workspace_sessions",
            column: "run_id");

        migrationBuilder.CreateIndex(
            name: "IX_development_workspace_sessions_workspace_id_state",
            table: "development_workspace_sessions",
            columns: WorkspaceState,
            filter: "closed_at_utc IS NULL");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DO $$
            BEGIN
                IF EXISTS (SELECT 1 FROM development_workspace_sessions) THEN
                    RAISE EXCEPTION 'workspace_session_history_present';
                END IF;
            END $$;
            """);
        migrationBuilder.DropTable(
            name: "development_workspace_sessions");
    }
}
