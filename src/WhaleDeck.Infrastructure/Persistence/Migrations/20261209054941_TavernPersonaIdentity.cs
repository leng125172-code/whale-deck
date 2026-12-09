using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace WhaleDeck.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class TavernPersonaIdentity : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "identity_json",
            table: "tavern_messages",
            type: "jsonb",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "tavern_persona_settings",
            columns: table => new
            {
                owner_subject = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                version = table.Column<long>(type: "bigint", nullable: false),
                settings_json = table.Column<string>(type: "jsonb", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_tavern_persona_settings", x => x.owner_subject);
                table.CheckConstraint("ck_tavern_persona_settings_version", "version > 0");
            });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "tavern_persona_settings");

        migrationBuilder.DropColumn(
            name: "identity_json",
            table: "tavern_messages");
    }
}
