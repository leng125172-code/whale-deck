using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace WhaleDeck.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class WebsiteAcmeRenewals : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "website_acme_renewals",
            columns: table => new
            {
                certificate_id = table.Column<Guid>(type: "uuid", nullable: false),
                owner_subject = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false, collation: "C"),
                source_order_id = table.Column<Guid>(type: "uuid", nullable: false),
                certificate_version = table.Column<long>(type: "bigint", nullable: false),
                revision = table.Column<long>(type: "bigint", nullable: false),
                state = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                protected_grant = table.Column<byte[]>(type: "bytea", nullable: true),
                due_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                lease = table.Column<Guid>(type: "uuid", nullable: true),
                lease_until_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_website_acme_renewals", x => x.certificate_id);
                table.CheckConstraint("ck_acme_renewal", "revision > 0 AND certificate_version > 0\nAND ((state = 'Scheduled' AND due_at_utc IS NOT NULL AND protected_grant IS NOT NULL\n      AND octet_length(protected_grant) BETWEEN 1 AND 16384)\n    OR (state IN ('Disabled','Paused') AND due_at_utc IS NULL AND protected_grant IS NULL AND lease IS NULL))\nAND ((lease IS NULL AND lease_until_utc IS NULL) OR (lease IS NOT NULL AND lease_until_utc IS NOT NULL))");
                table.ForeignKey(
                    name: "FK_website_acme_renewals_website_acme_orders_owner_subject_sou~",
                    columns: x => new { x.owner_subject, x.source_order_id },
                    principalTable: "website_acme_orders",
                    principalColumns: ["owner_subject", "id"],
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_website_acme_renewals_website_certificates_certificate_id",
                    column: x => x.certificate_id,
                    principalTable: "website_certificates",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_website_acme_renewals_due_at_utc_certificate_id",
            table: "website_acme_renewals",
            columns: ["due_at_utc", "certificate_id"],
            filter: "due_at_utc IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "IX_website_acme_renewals_owner_subject_source_order_id",
            table: "website_acme_renewals",
            columns: ["owner_subject", "source_order_id"]);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DO $$ BEGIN
                IF EXISTS (SELECT 1 FROM website_acme_renewals) THEN
                    RAISE EXCEPTION 'Cannot remove existing website ACME renewal preferences';
                END IF;
            END $$;
            """);
        migrationBuilder.DropTable(
            name: "website_acme_renewals");
    }
}
