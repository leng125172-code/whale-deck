using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace WhaleDeck.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class TavernWorldBookBindings : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "tavern_worldbook_bindings",
            columns: table => new
            {
                owner_subject = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                scope = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                target_id = table.Column<Guid>(type: "uuid", nullable: false),
                version = table.Column<long>(type: "bigint", nullable: false),
                primary_book_id = table.Column<Guid>(type: "uuid", nullable: true),
                book_ids = table.Column<string>(type: "jsonb", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_tavern_worldbook_bindings", x => new { x.owner_subject, x.scope, x.target_id });
                table.CheckConstraint("ck_tavern_worldbook_bindings_books", "jsonb_typeof(book_ids) = 'array' AND jsonb_array_length(book_ids) <= CASE WHEN scope IN ('persona','chat') THEN 1 ELSE 64 END");
                table.CheckConstraint("ck_tavern_worldbook_bindings_primary", "primary_book_id IS NULL OR (scope = 'character' AND book_ids @> jsonb_build_array(primary_book_id::text))");
                table.CheckConstraint("ck_tavern_worldbook_bindings_scope", "scope IN ('global','character','persona','chat') AND ((scope = 'global') = (target_id = '00000000-0000-0000-0000-000000000000'::uuid))");
                table.CheckConstraint("ck_tavern_worldbook_bindings_version", "version > 0");
                table.ForeignKey(
                    name: "FK_tavern_worldbook_bindings_tavern_worldbook_budgets_owner_su~",
                    column: x => x.owner_subject,
                    principalTable: "tavern_worldbook_budgets",
                    principalColumn: "owner_subject",
                    onDelete: ReferentialAction.Restrict);
            });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "tavern_worldbook_bindings");
    }
}
