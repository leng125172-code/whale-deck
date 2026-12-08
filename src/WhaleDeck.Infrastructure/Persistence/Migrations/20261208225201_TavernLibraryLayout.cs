using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace WhaleDeck.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class TavernLibraryLayout : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "tavern_library_layouts",
            columns: table => new
            {
                owner_subject = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                version = table.Column<long>(type: "bigint", nullable: false),
                folders_enabled = table.Column<bool>(type: "boolean", nullable: false),
                tags_json = table.Column<string>(type: "jsonb", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_tavern_library_layouts", x => x.owner_subject);
                table.CheckConstraint("ck_tavern_library_layouts_version", "version > 0");
            });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "tavern_library_layouts");
    }
}
