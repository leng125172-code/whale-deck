using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace WhaleDeck.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class WorkspaceRestoreWorkflow : Migration
    {
        private static readonly string[] DispatchColumns = ["available_at_utc", "id"];
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "development_workspace_restores",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    workspace_id = table.Column<Guid>(type: "uuid", nullable: false),
                    archive_id = table.Column<Guid>(type: "uuid", nullable: false),
                    verification_id = table.Column<Guid>(type: "uuid", nullable: false),
                    execution_subject = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    login_binding = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    phase = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    request_sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    submission_sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    authorization_required = table.Column<bool>(type: "boolean", nullable: false),
                    lease = table.Column<Guid>(type: "uuid", nullable: true),
                    lease_until_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    available_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    finished_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_development_workspace_restores", x => x.id);
                    table.CheckConstraint("ck_workspace_restore_finished", "(phase = 'Released') = (finished_at_utc IS NOT NULL) AND (finished_at_utc IS NULL OR NOT authorization_required)");
                    table.CheckConstraint("ck_workspace_restore_identity", "id <> archive_id AND id <> verification_id");
                    table.CheckConstraint("ck_workspace_restore_lease", "(lease IS NULL) = (lease_until_utc IS NULL) AND (lease IS NULL OR (NOT authorization_required AND phase NOT IN ('Interrupted','Succeeded','Released')))");
                    table.CheckConstraint("ck_workspace_restore_phase", "phase IN ('Submit','Run','Interrupted','Recover','Succeeded','Cancel','Cleanup','Release','Released')");
                    table.CheckConstraint("ck_workspace_restore_receipt", "(phase = 'Submit' AND request_sha256 IS NULL AND submission_sha256 IS NULL) OR (phase <> 'Submit' AND request_sha256 IS NOT NULL AND submission_sha256 IS NOT NULL AND request_sha256 ~ '^[a-f0-9]{64}$' AND submission_sha256 ~ '^[a-f0-9]{64}$')");
                    table.ForeignKey(
                        name: "FK_development_workspace_restores_development_workspace_archiv~",
                        column: x => x.archive_id,
                        principalTable: "development_workspace_archives",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_development_workspace_restores_development_workspace_archi~1",
                        column: x => x.verification_id,
                        principalTable: "development_workspace_archive_steps",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_development_workspace_restores_development_workspaces_works~",
                        column: x => x.workspace_id,
                        principalTable: "development_workspaces",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_development_workspace_restores_operation_jobs_id",
                        column: x => x.id,
                        principalTable: "operation_jobs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_development_workspace_restores_archive_id",
                table: "development_workspace_restores",
                column: "archive_id");

            migrationBuilder.CreateIndex(
                name: "IX_development_workspace_restores_available_at_utc_id",
                table: "development_workspace_restores",
                columns: DispatchColumns,
                filter: "finished_at_utc IS NULL AND NOT authorization_required AND phase NOT IN ('Interrupted','Succeeded')");

            migrationBuilder.CreateIndex(
                name: "IX_development_workspace_restores_verification_id",
                table: "development_workspace_restores",
                column: "verification_id");

            migrationBuilder.CreateIndex(
                name: "IX_development_workspace_restores_workspace_id",
                table: "development_workspace_restores",
                column: "workspace_id",
                unique: true,
                filter: "finished_at_utc IS NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "development_workspace_restores");
        }
    }
}
