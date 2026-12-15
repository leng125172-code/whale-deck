using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace WhaleDeck.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class WebsiteAvailability : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "website_availability_monitors",
            columns: table => new
            {
                site_id = table.Column<Guid>(type: "uuid", nullable: false),
                owner_subject = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false, collation: "C"),
                published_version = table.Column<long>(type: "bigint", nullable: false),
                revision = table.Column<long>(type: "bigint", nullable: false),
                listener_index = table.Column<int>(type: "integer", nullable: false),
                hostname_index = table.Column<int>(type: "integer", nullable: false),
                protected_grant = table.Column<byte[]>(type: "bytea", nullable: true),
                due_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                lease = table.Column<Guid>(type: "uuid", nullable: true),
                lease_until_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                checked_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                state = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                consecutive_failures = table.Column<int>(type: "integer", nullable: false),
                last_result = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: true),
                last_status = table.Column<int>(type: "integer", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_website_availability_monitors", x => x.site_id);
                table.CheckConstraint("ck_website_monitor_sample", "(consecutive_failures BETWEEN 0 AND 2 AND\n((last_result IS NULL AND last_status IS NULL AND checked_at_utc IS NULL AND consecutive_failures = 0)\nOR (checked_at_utc IS NOT NULL AND\n ((last_result = 'Response' AND last_status BETWEEN 200 AND 599)\n OR (last_result IN ('Timeout','ConnectionFailed','TlsFailed','GenerationMismatch','CheckFailed')\n     AND last_status IS NULL))))) IS TRUE");
                table.CheckConstraint("ck_website_monitor_schedule", "(revision > 0 AND published_version > 0 AND length(btrim(owner_subject)) > 0\nAND listener_index BETWEEN 0 AND 15 AND hostname_index BETWEEN 0 AND 31\nAND ((state IN ('Disabled','Paused') AND protected_grant IS NULL AND due_at_utc IS NULL AND lease IS NULL)\n   OR (state IN ('Pending','Up','Down','Indeterminate') AND due_at_utc IS NOT NULL\n       AND octet_length(protected_grant) BETWEEN 1 AND 16384))\nAND ((lease IS NULL) = (lease_until_utc IS NULL))) IS TRUE");
                table.ForeignKey(
                    name: "FK_website_availability_monitors_website_published_sites_site_~",
                    column: x => x.site_id,
                    principalTable: "website_published_sites",
                    principalColumn: "site_id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_website_availability_monitors_due_at_utc_site_id",
            table: "website_availability_monitors",
            columns: ["due_at_utc", "site_id"]);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DO $$ BEGIN
                IF EXISTS (SELECT 1 FROM website_availability_monitors) THEN
                    RAISE EXCEPTION 'Cannot remove existing website availability preferences';
                END IF;
            END $$;
            """);
        migrationBuilder.DropTable(
            name: "website_availability_monitors");
    }
}
