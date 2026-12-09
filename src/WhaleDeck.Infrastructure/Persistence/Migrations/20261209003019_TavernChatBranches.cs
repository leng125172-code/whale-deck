using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace WhaleDeck.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class TavernChatBranches : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "branch_kind",
            table: "tavern_conversations",
            type: "character varying(10)",
            maxLength: 10,
            nullable: true);

        migrationBuilder.AddColumn<Guid>(
            name: "parent_id",
            table: "tavern_conversations",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<Guid>(
            name: "parent_message_id",
            table: "tavern_conversations",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<long>(
            name: "parent_version",
            table: "tavern_conversations",
            type: "bigint",
            nullable: true);

        migrationBuilder.CreateIndex(
            name: "IX_tavern_conversations_owner_subject_parent_id",
            table: "tavern_conversations",
            columns: ["owner_subject", "parent_id"]);

        migrationBuilder.AddCheckConstraint(
            name: "ck_tavern_conversations_origin",
            table: "tavern_conversations",
            sql: "(parent_id IS NULL AND parent_message_id IS NULL AND parent_version IS NULL AND branch_kind IS NULL) OR (parent_id IS NOT NULL AND parent_id <> id AND parent_message_id IS NOT NULL AND parent_version IS NOT NULL AND parent_version > 0 AND branch_kind IS NOT NULL AND branch_kind IN ('branch', 'checkpoint'))");

        migrationBuilder.AddForeignKey(
            name: "FK_tavern_conversations_tavern_conversations_owner_subject_par~",
            table: "tavern_conversations",
            columns: ["owner_subject", "parent_id"],
            principalTable: "tavern_conversations",
            principalColumns: ["owner_subject", "id"],
            onDelete: ReferentialAction.Restrict);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(
            name: "FK_tavern_conversations_tavern_conversations_owner_subject_par~",
            table: "tavern_conversations");

        migrationBuilder.DropIndex(
            name: "IX_tavern_conversations_owner_subject_parent_id",
            table: "tavern_conversations");

        migrationBuilder.DropCheckConstraint(
            name: "ck_tavern_conversations_origin",
            table: "tavern_conversations");

        migrationBuilder.DropColumn(
            name: "branch_kind",
            table: "tavern_conversations");

        migrationBuilder.DropColumn(
            name: "parent_id",
            table: "tavern_conversations");

        migrationBuilder.DropColumn(
            name: "parent_message_id",
            table: "tavern_conversations");

        migrationBuilder.DropColumn(
            name: "parent_version",
            table: "tavern_conversations");
    }
}
