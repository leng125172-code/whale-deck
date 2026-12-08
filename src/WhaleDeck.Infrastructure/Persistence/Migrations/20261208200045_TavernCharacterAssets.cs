using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace WhaleDeck.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class TavernCharacterAssets : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "tavern_character_assets",
            columns: table => new
            {
                owner_subject = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                character_id = table.Column<Guid>(type: "uuid", nullable: false),
                archive = table.Column<byte[]>(type: "bytea", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_tavern_character_assets", x => new { x.owner_subject, x.character_id });
                table.CheckConstraint("ck_tavern_character_assets_size", "octet_length(archive) BETWEEN 1 AND 25165824");
                table.ForeignKey(
                    name: "FK_tavern_character_assets_tavern_characters_owner_subject_cha~",
                    columns: x => new { x.owner_subject, x.character_id },
                    principalTable: "tavern_characters",
                    principalColumns: ["owner_subject", "id"],
                    onDelete: ReferentialAction.Cascade);
            });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "tavern_character_assets");
    }
}
