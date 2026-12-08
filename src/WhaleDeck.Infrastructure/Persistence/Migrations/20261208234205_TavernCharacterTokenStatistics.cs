using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace WhaleDeck.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class TavernCharacterTokenStatistics : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(
            name: "cl100k_tokens",
            table: "tavern_characters",
            type: "integer",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "o200k_tokens",
            table: "tavern_characters",
            type: "integer",
            nullable: true);

        migrationBuilder.CreateIndex(
            name: "IX_tavern_characters_owner_subject_deleted_cl100k_tokens_id",
            table: "tavern_characters",
            columns: ["owner_subject", "deleted", "cl100k_tokens", "id"]);

        migrationBuilder.CreateIndex(
            name: "IX_tavern_characters_owner_subject_deleted_o200k_tokens_id",
            table: "tavern_characters",
            columns: ["owner_subject", "deleted", "o200k_tokens", "id"]);

        migrationBuilder.AddCheckConstraint(
            name: "ck_tavern_characters_token_counts",
            table: "tavern_characters",
            sql: "(cl100k_tokens IS NULL AND o200k_tokens IS NULL) OR (cl100k_tokens IS NOT NULL AND o200k_tokens IS NOT NULL AND cl100k_tokens >= 0 AND o200k_tokens >= 0)");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_tavern_characters_owner_subject_deleted_cl100k_tokens_id",
            table: "tavern_characters");

        migrationBuilder.DropIndex(
            name: "IX_tavern_characters_owner_subject_deleted_o200k_tokens_id",
            table: "tavern_characters");

        migrationBuilder.DropCheckConstraint(
            name: "ck_tavern_characters_token_counts",
            table: "tavern_characters");

        migrationBuilder.DropColumn(
            name: "cl100k_tokens",
            table: "tavern_characters");

        migrationBuilder.DropColumn(
            name: "o200k_tokens",
            table: "tavern_characters");
    }
}
