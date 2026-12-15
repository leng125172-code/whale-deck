using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace WhaleDeck.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class WebsiteMonitorDiagnostics : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "issue_code",
            table: "website_availability_monitors",
            type: "character varying(32)",
            maxLength: 32,
            nullable: true);

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "paused_at_utc",
            table: "website_availability_monitors",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.AddCheckConstraint(
            name: "ck_website_monitor_issue",
            table: "website_availability_monitors",
            sql: "((issue_code IS NULL AND paused_at_utc IS NULL)\nOR (state = 'Paused' AND paused_at_utc IS NOT NULL AND last_result IS NULL\n    AND issue_code IN ('AdministratorRequired','RuntimeChanged','AuthorizationRequired'))\nOR (state IN ('Pending','Up','Down','Indeterminate') AND paused_at_utc IS NULL\n    AND last_result = 'CheckFailed' AND issue_code = 'IdentityUnavailable')) IS TRUE");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropCheckConstraint(
            name: "ck_website_monitor_issue",
            table: "website_availability_monitors");

        migrationBuilder.DropColumn(
            name: "issue_code",
            table: "website_availability_monitors");

        migrationBuilder.DropColumn(
            name: "paused_at_utc",
            table: "website_availability_monitors");
    }
}
