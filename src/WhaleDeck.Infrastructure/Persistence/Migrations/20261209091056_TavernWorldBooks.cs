using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace WhaleDeck.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class TavernWorldBooks : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "tavern_worldbook_budgets",
            columns: table => new
            {
                owner_subject = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_tavern_worldbook_budgets", x => x.owner_subject);
            });

        migrationBuilder.CreateTable(
            name: "tavern_worldbooks",
            columns: table => new
            {
                owner_subject = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                version = table.Column<long>(type: "bigint", nullable: false),
                deleted = table.Column<bool>(type: "boolean", nullable: false),
                name = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                entry_count = table.Column<int>(type: "integer", nullable: false),
                draft_json = table.Column<string>(type: "jsonb", nullable: false),
                created_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_tavern_worldbooks", x => new { x.owner_subject, x.id });
                table.CheckConstraint("ck_tavern_worldbooks_deleted", "NOT deleted OR (name = '' AND entry_count = 0 AND draft_json = '{}'::jsonb)");
                table.CheckConstraint("ck_tavern_worldbooks_entries", "entry_count BETWEEN 0 AND 2048");
                table.CheckConstraint("ck_tavern_worldbooks_version", "version > 0");
                table.ForeignKey(
                    name: "FK_tavern_worldbooks_tavern_worldbook_budgets_owner_subject",
                    column: x => x.owner_subject,
                    principalTable: "tavern_worldbook_budgets",
                    principalColumn: "owner_subject",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_tavern_worldbooks_owner_subject_deleted_name_id",
            table: "tavern_worldbooks",
            columns: ["owner_subject", "deleted", "name", "id"]);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "tavern_worldbooks");

        migrationBuilder.DropTable(
            name: "tavern_worldbook_budgets");
    }
}
