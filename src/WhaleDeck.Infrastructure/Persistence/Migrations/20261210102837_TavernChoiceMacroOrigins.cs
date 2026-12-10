using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace WhaleDeck.Infrastructure.Persistence.Migrations;
/// <inheritdoc />
public partial class TavernChoiceMacroOrigins : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<Guid>(
            name: "macro_origin_id",
            table: "tavern_conversations",
            type: "uuid",
            nullable: false,
            defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

        // Every pre-existing branch/checkpoint inherits its root's stable identity.
        // Include deleted ancestors: their records still anchor surviving branches.
        migrationBuilder.Sql("""
            WITH RECURSIVE origins AS (
                SELECT owner_subject, id, id AS origin
                FROM tavern_conversations WHERE parent_id IS NULL
                UNION ALL
                SELECT child.owner_subject, child.id, parent.origin
                FROM tavern_conversations child
                JOIN origins parent ON child.owner_subject = parent.owner_subject AND child.parent_id = parent.id
            )
            UPDATE tavern_conversations chat SET macro_origin_id = origins.origin
            FROM origins WHERE chat.owner_subject = origins.owner_subject AND chat.id = origins.id;
            ALTER TABLE tavern_conversations ALTER COLUMN macro_origin_id DROP DEFAULT;
            """);

        migrationBuilder.AddCheckConstraint(
            name: "ck_tavern_conversations_macro_origin",
            table: "tavern_conversations",
            sql: "macro_origin_id <> '00000000-0000-0000-0000-000000000000'::uuid");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropCheckConstraint(
            name: "ck_tavern_conversations_macro_origin",
            table: "tavern_conversations");

        migrationBuilder.DropColumn(
            name: "macro_origin_id",
            table: "tavern_conversations");
    }
}
