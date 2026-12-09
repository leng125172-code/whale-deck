using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace WhaleDeck.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class TavernConversationHistory : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "tavern_conversations",
            columns: table => new
            {
                owner_subject = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                character_id = table.Column<Guid>(type: "uuid", nullable: false),
                character_name = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                title = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                version = table.Column<long>(type: "bigint", nullable: false),
                deleted = table.Column<bool>(type: "boolean", nullable: false),
                created_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                last_activity_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_tavern_conversations", x => new { x.owner_subject, x.id });
                table.CheckConstraint("ck_tavern_conversations_title", "(deleted AND title = '' AND character_name = '') OR (NOT deleted AND title <> '')");
                table.CheckConstraint("ck_tavern_conversations_version", "version > 0");
                table.ForeignKey(
                    name: "FK_tavern_conversations_tavern_characters_owner_subject_charac~",
                    columns: x => new { x.owner_subject, x.character_id },
                    principalTable: "tavern_characters",
                    principalColumns: ["owner_subject", "id"],
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "tavern_messages",
            columns: table => new
            {
                owner_subject = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                conversation_id = table.Column<Guid>(type: "uuid", nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                position = table.Column<long>(type: "bigint", nullable: false),
                speaker = table.Column<string>(type: "character varying(12)", maxLength: 12, nullable: false),
                copied_from_id = table.Column<Guid>(type: "uuid", nullable: true),
                text = table.Column<string>(type: "character varying(16000)", maxLength: 16000, nullable: false),
                excluded = table.Column<bool>(type: "boolean", nullable: false),
                deleted = table.Column<bool>(type: "boolean", nullable: false),
                created_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_tavern_messages", x => new { x.owner_subject, x.conversation_id, x.id });
                table.CheckConstraint("ck_tavern_messages_position", "position > 0");
                table.CheckConstraint("ck_tavern_messages_speaker", "speaker IN ('user','character')");
                table.CheckConstraint("ck_tavern_messages_text", "(deleted AND text = '') OR (NOT deleted AND text <> '')");
                table.ForeignKey(
                    name: "FK_tavern_messages_tavern_conversations_owner_subject_conversa~",
                    columns: x => new { x.owner_subject, x.conversation_id },
                    principalTable: "tavern_conversations",
                    principalColumns: ["owner_subject", "id"],
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_tavern_conversations_owner_subject_character_id_deleted_las~",
            table: "tavern_conversations",
            columns: ["owner_subject", "character_id", "deleted", "last_activity_at_utc"]);

        migrationBuilder.CreateIndex(
            name: "IX_tavern_conversations_owner_subject_deleted_updated_at_utc_id",
            table: "tavern_conversations",
            columns: ["owner_subject", "deleted", "updated_at_utc", "id"]);

        migrationBuilder.CreateIndex(
            name: "IX_tavern_messages_owner_subject_conversation_id_deleted_posit~",
            table: "tavern_messages",
            columns: ["owner_subject", "conversation_id", "deleted", "position"]);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "tavern_messages");

        migrationBuilder.DropTable(
            name: "tavern_conversations");
    }
}
