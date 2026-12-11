using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace WhaleDeck.Infrastructure.Persistence.Migrations;
/// <inheritdoc />
public partial class TavernCharacterAuthorNotes : Migration
{
    private static readonly string[] CharacterKey = ["owner_subject", "id"];
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "tavern_character_author_notes",
            columns: table => new
            {
                owner_subject = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                character_id = table.Column<Guid>(type: "uuid", nullable: false),
                version = table.Column<long>(type: "bigint", nullable: false),
                content = table.Column<string>(type: "text", nullable: false),
                enabled = table.Column<bool>(type: "boolean", nullable: false),
                position = table.Column<int>(type: "integer", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_tavern_character_author_notes", x => new { x.owner_subject, x.character_id });
                table.CheckConstraint("ck_tavern_character_author_notes_content", "octet_length(content) <= 65536");
                table.CheckConstraint("ck_tavern_character_author_notes_position", "position BETWEEN 0 AND 2");
                table.CheckConstraint("ck_tavern_character_author_notes_version", "version > 0");
                table.ForeignKey(
                    name: "FK_tavern_character_author_notes_tavern_characters_owner_subje~",
                    columns: x => new { x.owner_subject, x.character_id },
                    principalTable: "tavern_characters",
                    principalColumns: CharacterKey,
                    onDelete: ReferentialAction.Cascade);
            });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "tavern_character_author_notes");
    }
}
