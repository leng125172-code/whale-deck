using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace WhaleDeck.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class WebsiteAcmeVerification : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<byte[]>(
            name: "protected_verification",
            table: "website_acme_orders",
            type: "bytea",
            nullable: true);

        migrationBuilder.AddColumn<bool>(
            name: "verification_failed",
            table: "website_acme_orders",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.CreateIndex(
            name: "IX_website_acme_orders_updated_at_utc_id",
            table: "website_acme_orders",
            columns: ["updated_at_utc", "id"],
            filter: "protected_verification IS NOT NULL");

        migrationBuilder.AddCheckConstraint(
            name: "ck_acme_verification",
            table: "website_acme_orders",
            sql: "(protected_verification IS NULL OR\n (state='Ordered' AND NOT verification_failed AND octet_length(protected_verification) BETWEEN 1 AND 8192))\nAND (NOT verification_failed OR (state='Ordered' AND lease IS NULL))");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DO $$
            BEGIN
              IF EXISTS (SELECT 1 FROM website_acme_orders WHERE protected_verification IS NOT NULL) THEN
                RAISE EXCEPTION 'WEBSITE_ACME_VERIFICATION_PENDING';
              END IF;
            END $$;
            """);

        migrationBuilder.DropIndex(
            name: "IX_website_acme_orders_updated_at_utc_id",
            table: "website_acme_orders");

        migrationBuilder.DropCheckConstraint(
            name: "ck_acme_verification",
            table: "website_acme_orders");

        migrationBuilder.DropColumn(
            name: "protected_verification",
            table: "website_acme_orders");

        migrationBuilder.DropColumn(
            name: "verification_failed",
            table: "website_acme_orders");
    }
}
