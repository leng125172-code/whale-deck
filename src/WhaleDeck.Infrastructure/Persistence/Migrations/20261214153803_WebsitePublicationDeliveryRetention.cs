using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace WhaleDeck.Infrastructure.Persistence.Migrations;
/// <inheritdoc />
public partial class WebsitePublicationDeliveryRetention : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "website_publication_delivery_retirements",
            columns: table => new
            {
                plan_id = table.Column<Guid>(type: "uuid", nullable: false),
                envelope_sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                created_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                expires_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                retired_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                audit_event_id = table.Column<Guid>(type: "uuid", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_website_publication_delivery_retirements", x => x.plan_id);
                table.CheckConstraint("ck_website_delivery_retirement", "envelope_sha256 ~ '^[a-f0-9]{64}$' AND expires_at_utc = created_at_utc + interval '5 minutes' AND retired_at_utc >= expires_at_utc");
                table.ForeignKey(
                    name: "FK_website_publication_delivery_retirements_audit_events_audit~",
                    column: x => x.audit_event_id,
                    principalTable: "audit_events",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_website_publication_delivery_retirements_website_publicatio~",
                    column: x => x.plan_id,
                    principalTable: "website_publication_plans",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_website_publication_deliveries_expires_at_utc_plan_id",
            table: "website_publication_deliveries",
            columns: ["expires_at_utc", "plan_id"]);

        migrationBuilder.CreateIndex(
            name: "IX_website_publication_delivery_retirements_audit_event_id",
            table: "website_publication_delivery_retirements",
            column: "audit_event_id");
        migrationBuilder.Sql(WebsitePublicationDeliveryRetentionSql.Up);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(WebsitePublicationDeliveryRetentionSql.Down);
        migrationBuilder.DropTable(
            name: "website_publication_delivery_retirements");

        migrationBuilder.DropIndex(
            name: "IX_website_publication_deliveries_expires_at_utc_plan_id",
            table: "website_publication_deliveries");
    }
}
