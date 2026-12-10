using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace WhaleDeck.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class TavernWorldTimedState : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "tavern_world_timed_states",
            columns: table => new
            {
                owner_subject = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                conversation_id = table.Column<Guid>(type: "uuid", nullable: false),
                version = table.Column<long>(type: "bigint", nullable: false),
                state_json = table.Column<string>(type: "jsonb", nullable: false),
                updated_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_tavern_world_timed_states", x => new { x.owner_subject, x.conversation_id });
                table.CheckConstraint("ck_tavern_world_timed_state", "jsonb_typeof(state_json) = 'object' AND octet_length(state_json::text) <= 4194304");
                table.CheckConstraint("ck_tavern_world_timed_version", "version > 0");
                table.ForeignKey(
                    name: "FK_tavern_world_timed_states_tavern_conversations_owner_subjec~",
                    columns: x => new { x.owner_subject, x.conversation_id },
                    principalTable: "tavern_conversations",
                    principalColumns: ["owner_subject", "id"],
                    onDelete: ReferentialAction.Cascade);
            });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "tavern_world_timed_states");
    }
}
