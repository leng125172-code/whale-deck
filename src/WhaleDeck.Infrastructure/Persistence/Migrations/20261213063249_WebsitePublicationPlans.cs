using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace WhaleDeck.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class WebsitePublicationPlans : Migration
{
    private static readonly string[] OwnerKeyColumns = ["actor_subject", "idempotency_key"];
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "website_publication_plans",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                site_id = table.Column<Guid>(type: "uuid", nullable: false),
                idempotency_key = table.Column<Guid>(type: "uuid", nullable: false),
                actor_subject = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false, collation: "C"),
                login_binding = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false, collation: "C"),
                request_sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                plan_json = table.Column<string>(type: "text", nullable: false),
                plan_sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                created_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                expires_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                state = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                settled_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_website_publication_plans", x => x.id);
                table.CheckConstraint("ck_website_publication_plan_identity", "id <> '00000000-0000-0000-0000-000000000000'::uuid AND idempotency_key <> '00000000-0000-0000-0000-000000000000'::uuid AND length(btrim(actor_subject)) > 0 AND login_binding ~ '^[A-F0-9]{64}$' AND request_sha256 ~ '^[a-f0-9]{64}$'");
                table.CheckConstraint("ck_website_publication_plan_json", "octet_length(plan_json) BETWEEN 2 AND 32768 AND jsonb_typeof(plan_json::jsonb) = 'object' AND plan_sha256 = encode(sha256(convert_to(plan_json,'UTF8')),'hex')");
                table.CheckConstraint("ck_website_publication_plan_state", "(expires_at_utc = created_at_utc + interval '5 minutes' AND ((state = 'Ready' AND settled_at_utc IS NULL) OR (state = 'Registered' AND settled_at_utc >= created_at_utc AND settled_at_utc < expires_at_utc) OR (state = 'Expired' AND settled_at_utc >= expires_at_utc))) IS TRUE");
                table.ForeignKey(
                    name: "FK_website_publication_plans_website_drafts_site_id",
                    column: x => x.site_id,
                    principalTable: "website_drafts",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_website_publication_plans_actor_subject_idempotency_key",
            table: "website_publication_plans",
            columns: OwnerKeyColumns,
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_website_publication_plans_site_id",
            table: "website_publication_plans",
            column: "site_id");

        migrationBuilder.Sql(WebsitePublicationPlanSql.Create);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(WebsitePublicationPlanSql.DownGuard);
        migrationBuilder.DropTable(
            name: "website_publication_plans");
    }
}
