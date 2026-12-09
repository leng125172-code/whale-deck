using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace WhaleDeck.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class TavernPersonaChatBindings : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<Guid>(
            name: "persona_id",
            table: "tavern_conversations",
            type: "uuid",
            nullable: true);

        migrationBuilder.CreateIndex(
            name: "IX_tavern_conversations_owner_subject_persona_id",
            table: "tavern_conversations",
            columns: ["owner_subject", "persona_id"]);

        migrationBuilder.AddCheckConstraint(
            name: "ck_tavern_conversations_persona",
            table: "tavern_conversations",
            sql: "persona_id IS NULL OR persona_id <> '00000000-0000-0000-0000-000000000000'::uuid");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_tavern_conversations_owner_subject_persona_id",
            table: "tavern_conversations");

        migrationBuilder.DropCheckConstraint(
            name: "ck_tavern_conversations_persona",
            table: "tavern_conversations");

        migrationBuilder.DropColumn(
            name: "persona_id",
            table: "tavern_conversations");
    }
}
