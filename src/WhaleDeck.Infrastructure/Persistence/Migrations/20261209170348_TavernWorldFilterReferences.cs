using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace WhaleDeck.Infrastructure.Persistence.Migrations;
/// <inheritdoc />
public partial class TavernWorldFilterReferences : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "tavern_world_tag_references",
            columns: table => new
            {
                owner_subject = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                name = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                name_key = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                active = table.Column<bool>(type: "boolean", nullable: false),
                version = table.Column<long>(type: "bigint", nullable: false),
                created_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_tavern_world_tag_references", x => new { x.owner_subject, x.id });
                table.CheckConstraint("ck_tavern_world_tag_references_name", "NOT active OR (name <> '' AND name_key <> '')");
                table.CheckConstraint("ck_tavern_world_tag_references_version", "version > 0");
            });

        migrationBuilder.CreateIndex(
            name: "IX_tavern_world_tag_references_owner_subject_name_key_active",
            table: "tavern_world_tag_references",
            columns: ["owner_subject", "name_key", "active"]);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "tavern_world_tag_references");
    }
}
