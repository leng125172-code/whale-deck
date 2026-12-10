using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace WhaleDeck.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class TavernAuthorNoteSettings : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "tavern_author_note_settings",
            columns: table => new
            {
                owner_subject = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                version = table.Column<long>(type: "bigint", nullable: false),
                note_json = table.Column<string>(type: "jsonb", nullable: false),
                allow_world_scan = table.Column<bool>(type: "boolean", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_tavern_author_note_settings", x => x.owner_subject);
                table.CheckConstraint("ck_tavern_author_note_settings_version", "version > 0");
            });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "tavern_author_note_settings");
    }
}
