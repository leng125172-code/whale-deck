using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace WhaleDeck.Infrastructure.Persistence.Migrations;
/// <inheritdoc />
public partial class WebsitePublicationDeliveries : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "website_publication_deliveries",
            columns: table => new
            {
                plan_id = table.Column<Guid>(type: "uuid", nullable: false),
                envelope_json = table.Column<string>(type: "text", nullable: false),
                envelope_sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                created_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                expires_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_website_publication_deliveries", x => x.plan_id);
                table.CheckConstraint("ck_website_publication_delivery_json", "octet_length(envelope_json) BETWEEN 2 AND 2097152 AND jsonb_typeof(envelope_json::jsonb) = 'object' AND envelope_sha256 = encode(sha256(convert_to(envelope_json,'UTF8')),'hex')");
                table.CheckConstraint("ck_website_publication_delivery_time", "expires_at_utc = created_at_utc + interval '5 minutes'");
                table.ForeignKey(
                    name: "FK_website_publication_deliveries_website_publication_plans_pl~",
                    column: x => x.plan_id,
                    principalTable: "website_publication_plans",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });
        migrationBuilder.Sql(WebsitePublicationDeliverySql.Up);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(WebsitePublicationDeliverySql.Down);
        migrationBuilder.DropTable(
            name: "website_publication_deliveries");
    }
}
