using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace WhaleDeck.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class TavernCharacterLibrary : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "created_at_utc",
            table: "tavern_characters",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.Sql("UPDATE tavern_characters SET created_at_utc = updated_at_utc;");

        migrationBuilder.AlterColumn<DateTimeOffset>(
            name: "created_at_utc",
            table: "tavern_characters",
            type: "timestamp with time zone",
            nullable: false,
            oldClrType: typeof(DateTimeOffset),
            oldType: "timestamp with time zone",
            oldNullable: true);

        migrationBuilder.AddColumn<bool>(
            name: "favorite",
            table: "tavern_characters",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<string[]>(
            name: "library_tags",
            table: "tavern_characters",
            type: "text[]",
            nullable: false,
            defaultValue: Array.Empty<string>());

        migrationBuilder.CreateIndex(
            name: "IX_tavern_characters_owner_subject_deleted_created_at_utc_id",
            table: "tavern_characters",
            columns: ["owner_subject", "deleted", "created_at_utc", "id"]);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_tavern_characters_owner_subject_deleted_created_at_utc_id",
            table: "tavern_characters");

        migrationBuilder.DropColumn(
            name: "created_at_utc",
            table: "tavern_characters");

        migrationBuilder.DropColumn(
            name: "favorite",
            table: "tavern_characters");

        migrationBuilder.DropColumn(
            name: "library_tags",
            table: "tavern_characters");
    }
}
