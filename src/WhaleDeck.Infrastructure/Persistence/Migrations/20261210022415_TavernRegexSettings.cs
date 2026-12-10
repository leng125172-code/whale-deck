using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace WhaleDeck.Infrastructure.Persistence.Migrations;
/// <inheritdoc />
public partial class TavernRegexSettings : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "tavern_regex_settings",
            columns: table => new
            {
                owner_subject = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                target_id = table.Column<Guid>(type: "uuid", nullable: false),
                character_id = table.Column<Guid>(type: "uuid", nullable: true),
                version = table.Column<long>(type: "bigint", nullable: false),
                enabled = table.Column<bool>(type: "boolean", nullable: false),
                scripts_json = table.Column<string>(type: "jsonb", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_tavern_regex_settings", x => new { x.owner_subject, x.target_id });
                table.CheckConstraint("ck_tavern_regex_scripts", "jsonb_typeof(scripts_json) = 'array' AND jsonb_array_length(scripts_json) <= 64 AND octet_length(scripts_json::text) <= 2500000");
                table.CheckConstraint("ck_tavern_regex_target", "target_id = coalesce(character_id, '00000000-0000-0000-0000-000000000000'::uuid) AND (character_id IS NULL OR character_id <> '00000000-0000-0000-0000-000000000000'::uuid)");
                table.CheckConstraint("ck_tavern_regex_version", "version > 0");
                table.ForeignKey(
                    name: "FK_tavern_regex_settings_tavern_characters_owner_subject_chara~",
                    columns: x => new { x.owner_subject, x.character_id },
                    principalTable: "tavern_characters",
                    principalColumns: ["owner_subject", "id"],
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_tavern_regex_settings_owner_subject_character_id",
            table: "tavern_regex_settings",
            columns: ["owner_subject", "character_id"]);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "tavern_regex_settings");
    }
}
