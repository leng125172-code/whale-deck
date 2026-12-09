using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace WhaleDeck.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class TavernPersonaAvatars : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "tavern_persona_avatars",
            columns: table => new
            {
                owner_subject = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                persona_id = table.Column<Guid>(type: "uuid", nullable: false),
                image = table.Column<byte[]>(type: "bytea", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_tavern_persona_avatars", x => new { x.owner_subject, x.persona_id });
                table.CheckConstraint("ck_tavern_persona_avatars_bytes", "octet_length(image) > 0 AND octet_length(image) <= 8388608");
                table.ForeignKey(
                    name: "FK_tavern_persona_avatars_tavern_persona_settings_owner_subject",
                    column: x => x.owner_subject,
                    principalTable: "tavern_persona_settings",
                    principalColumn: "owner_subject",
                    onDelete: ReferentialAction.Cascade);
            });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "tavern_persona_avatars");
    }
}
