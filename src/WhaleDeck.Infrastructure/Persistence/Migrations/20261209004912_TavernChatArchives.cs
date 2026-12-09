using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace WhaleDeck.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class TavernChatArchives : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropCheckConstraint(
            name: "ck_tavern_messages_text",
            table: "tavern_messages");

        migrationBuilder.AddColumn<string>(
            name: "source_json",
            table: "tavern_messages",
            type: "jsonb",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "header_json",
            table: "tavern_conversations",
            type: "jsonb",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "import_digest",
            table: "tavern_conversations",
            type: "character varying(64)",
            maxLength: 64,
            nullable: true);

        migrationBuilder.AddCheckConstraint(
            name: "ck_tavern_messages_text",
            table: "tavern_messages",
            sql: "NOT deleted OR text = ''");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropCheckConstraint(
            name: "ck_tavern_messages_text",
            table: "tavern_messages");

        migrationBuilder.DropColumn(
            name: "source_json",
            table: "tavern_messages");

        migrationBuilder.DropColumn(
            name: "header_json",
            table: "tavern_conversations");

        migrationBuilder.DropColumn(
            name: "import_digest",
            table: "tavern_conversations");

        // Historical empty imported messages remain readable after a downgrade.
        // PostgreSQL still enforces the former rule on new or updated rows.
        migrationBuilder.Sql("""
            ALTER TABLE tavern_messages ADD CONSTRAINT ck_tavern_messages_text
            CHECK ((deleted AND text = '') OR (NOT deleted AND text <> '')) NOT VALID;
            """);
    }
}
