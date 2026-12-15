using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace WhaleDeck.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class WebsiteAcmeReceipts : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_website_acme_orders_owner_subject_certificate_id",
            table: "website_acme_orders");

        migrationBuilder.DropCheckConstraint(
            name: "ck_acme_state",
            table: "website_acme_orders");

        migrationBuilder.CreateIndex(
            name: "IX_website_acme_orders_owner_subject_certificate_id",
            table: "website_acme_orders",
            columns: ["owner_subject", "certificate_id"],
            unique: true,
            filter: "state NOT IN ('Issued','Stored','Closed')");

        migrationBuilder.AddCheckConstraint(
            name: "ck_acme_state",
            table: "website_acme_orders",
            sql: "(state IN ('Stored','Closed') AND protected_key IS NULL AND protected_order IS NULL AND protected_chain IS NULL\n OR protected_key IS NOT NULL AND ((state='Submitting' AND protected_order IS NULL AND protected_chain IS NULL)\nOR (state IN ('Ordered','ReceiptPending') AND protected_order IS NOT NULL AND protected_chain IS NULL)\nOR (state='Issued' AND protected_order IS NOT NULL AND protected_chain IS NOT NULL)))\nAND ((lease IS NULL AND lease_until_utc IS NULL) OR\n     (state='Ordered' AND lease IS NOT NULL AND lease_until_utc IS NOT NULL AND lease_until_utc > updated_at_utc))");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DO $$
            BEGIN
              IF EXISTS (SELECT 1 FROM website_acme_orders WHERE state IN ('ReceiptPending','Closed')) THEN
                RAISE EXCEPTION 'WEBSITE_ACME_RECEIPTS_REQUIRE_CURRENT_SCHEMA';
              END IF;
            END $$;
            """);

        migrationBuilder.DropIndex(
            name: "IX_website_acme_orders_owner_subject_certificate_id",
            table: "website_acme_orders");

        migrationBuilder.DropCheckConstraint(
            name: "ck_acme_state",
            table: "website_acme_orders");

        migrationBuilder.CreateIndex(
            name: "IX_website_acme_orders_owner_subject_certificate_id",
            table: "website_acme_orders",
            columns: ["owner_subject", "certificate_id"],
            unique: true,
            filter: "state NOT IN ('Issued','Stored')");

        migrationBuilder.AddCheckConstraint(
            name: "ck_acme_state",
            table: "website_acme_orders",
            sql: "(state='Stored' AND protected_key IS NULL AND protected_order IS NULL AND protected_chain IS NULL\n OR protected_key IS NOT NULL AND ((state='Submitting' AND protected_order IS NULL AND protected_chain IS NULL)\nOR (state='Ordered' AND protected_order IS NOT NULL AND protected_chain IS NULL)\nOR (state='Issued' AND protected_order IS NOT NULL AND protected_chain IS NOT NULL)))\nAND ((lease IS NULL AND lease_until_utc IS NULL) OR\n     (state='Ordered' AND lease IS NOT NULL AND lease_until_utc IS NOT NULL AND lease_until_utc > updated_at_utc))");
    }
}
