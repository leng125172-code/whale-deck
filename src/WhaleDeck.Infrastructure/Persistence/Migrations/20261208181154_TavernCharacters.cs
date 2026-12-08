using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace WhaleDeck.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class TavernCharacters : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "tavern_characters",
            columns: table => new
            {
                owner_subject = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                version = table.Column<long>(type: "bigint", nullable: false),
                deleted = table.Column<bool>(type: "boolean", nullable: false),
                updated_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                name = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                description = table.Column<string>(type: "character varying(16000)", maxLength: 16000, nullable: false),
                personality = table.Column<string>(type: "character varying(8000)", maxLength: 8000, nullable: false),
                scenario = table.Column<string>(type: "character varying(8000)", maxLength: 8000, nullable: false),
                greeting = table.Column<string>(type: "character varying(8000)", maxLength: 8000, nullable: false),
                alternate_greetings = table.Column<string[]>(type: "text[]", nullable: false),
                example_dialogue = table.Column<string>(type: "character varying(16000)", maxLength: 16000, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_tavern_characters", x => new { x.owner_subject, x.id });
                table.CheckConstraint("ck_tavern_characters_version", "version > 0");
            });

        migrationBuilder.CreateIndex(
            name: "IX_tavern_characters_owner_subject_deleted_name_id",
            table: "tavern_characters",
            columns: ["owner_subject", "deleted", "name", "id"]);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "tavern_characters");
    }
}
