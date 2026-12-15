using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace WhaleDeck.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class WebsiteAcmeCertificateStorage : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropCheckConstraint(
            name: "ck_website_certificate_state",
            table: "website_certificates");

        migrationBuilder.DropIndex(
            name: "IX_website_acme_orders_owner_subject_certificate_id",
            table: "website_acme_orders");

        migrationBuilder.DropCheckConstraint(
            name: "ck_acme_order",
            table: "website_acme_orders");

        migrationBuilder.DropCheckConstraint(
            name: "ck_acme_state",
            table: "website_acme_orders");

        migrationBuilder.AlterColumn<byte[]>(
            name: "protected_key",
            table: "website_acme_orders",
            type: "bytea",
            nullable: true,
            oldClrType: typeof(byte[]),
            oldType: "bytea");

        migrationBuilder.AddCheckConstraint(
            name: "ck_website_certificate_state",
            table: "website_certificates",
            sql: "origin IN ('Imported','SelfSigned','Acme') AND updated_at_utc >= created_at_utc AND\n((state = 'Active' AND octet_length(protected_key) BETWEEN 1 AND 32768) OR (state = 'Deleted' AND protected_key IS NULL)) IS TRUE");

        migrationBuilder.CreateIndex(
            name: "IX_website_acme_orders_owner_subject_certificate_id",
            table: "website_acme_orders",
            columns: ["owner_subject", "certificate_id"],
            unique: true,
            filter: "state NOT IN ('Issued','Stored')");

        migrationBuilder.AddCheckConstraint(
            name: "ck_acme_order",
            table: "website_acme_orders",
            sql: "id <> '00000000-0000-0000-0000-000000000000'::uuid AND certificate_id <> '00000000-0000-0000-0000-000000000000'::uuid\nAND request_sha256 ~ '^[a-f0-9]{64}$' AND updated_at_utc >= created_at_utc\nAND octet_length(protected_request) BETWEEN 1 AND 16384\nAND (protected_key IS NULL OR octet_length(protected_key) BETWEEN 1 AND 4096)\nAND (protected_order IS NULL OR octet_length(protected_order) BETWEEN 1 AND 16384)\nAND (protected_chain IS NULL OR octet_length(protected_chain) BETWEEN 1 AND 1100000)");

        migrationBuilder.AddCheckConstraint(
            name: "ck_acme_state",
            table: "website_acme_orders",
            sql: "(state='Stored' AND protected_key IS NULL AND protected_order IS NULL AND protected_chain IS NULL\n OR protected_key IS NOT NULL AND ((state='Submitting' AND protected_order IS NULL AND protected_chain IS NULL)\nOR (state='Ordered' AND protected_order IS NOT NULL AND protected_chain IS NULL)\nOR (state='Issued' AND protected_order IS NOT NULL AND protected_chain IS NOT NULL)))\nAND ((lease IS NULL AND lease_until_utc IS NULL) OR\n     (state='Ordered' AND lease IS NOT NULL AND lease_until_utc IS NOT NULL AND lease_until_utc > updated_at_utc))");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            LOCK TABLE website_acme_orders, website_certificates IN ACCESS EXCLUSIVE MODE;
            DO $$ BEGIN
                IF EXISTS (SELECT FROM website_acme_orders WHERE state='Stored')
                    OR EXISTS (SELECT FROM website_certificates WHERE origin='Acme') THEN
                    RAISE EXCEPTION 'website_acme_downgrade_requires_empty_history';
                END IF;
            END $$;
            """);
        migrationBuilder.DropCheckConstraint(
            name: "ck_website_certificate_state",
            table: "website_certificates");

        migrationBuilder.DropIndex(
            name: "IX_website_acme_orders_owner_subject_certificate_id",
            table: "website_acme_orders");

        migrationBuilder.DropCheckConstraint(
            name: "ck_acme_order",
            table: "website_acme_orders");

        migrationBuilder.DropCheckConstraint(
            name: "ck_acme_state",
            table: "website_acme_orders");

        migrationBuilder.AlterColumn<byte[]>(
            name: "protected_key",
            table: "website_acme_orders",
            type: "bytea",
            nullable: false,
            oldClrType: typeof(byte[]),
            oldType: "bytea",
            oldNullable: true);

        migrationBuilder.AddCheckConstraint(
            name: "ck_website_certificate_state",
            table: "website_certificates",
            sql: "origin IN ('Imported','SelfSigned') AND updated_at_utc >= created_at_utc AND\n((state = 'Active' AND octet_length(protected_key) BETWEEN 1 AND 32768) OR (state = 'Deleted' AND protected_key IS NULL)) IS TRUE");

        migrationBuilder.CreateIndex(
            name: "IX_website_acme_orders_owner_subject_certificate_id",
            table: "website_acme_orders",
            columns: ["owner_subject", "certificate_id"],
            unique: true,
            filter: "state <> 'Issued'");

        migrationBuilder.AddCheckConstraint(
            name: "ck_acme_order",
            table: "website_acme_orders",
            sql: "id <> '00000000-0000-0000-0000-000000000000'::uuid AND certificate_id <> '00000000-0000-0000-0000-000000000000'::uuid\nAND request_sha256 ~ '^[a-f0-9]{64}$' AND updated_at_utc >= created_at_utc\nAND octet_length(protected_request) BETWEEN 1 AND 16384 AND octet_length(protected_key) BETWEEN 1 AND 4096\nAND (protected_order IS NULL OR octet_length(protected_order) BETWEEN 1 AND 16384)\nAND (protected_chain IS NULL OR octet_length(protected_chain) BETWEEN 1 AND 1100000)");

        migrationBuilder.AddCheckConstraint(
            name: "ck_acme_state",
            table: "website_acme_orders",
            sql: "((state='Submitting' AND protected_order IS NULL AND protected_chain IS NULL)\nOR (state='Ordered' AND protected_order IS NOT NULL AND protected_chain IS NULL)\nOR (state='Issued' AND protected_order IS NOT NULL AND protected_chain IS NOT NULL))\nAND ((lease IS NULL AND lease_until_utc IS NULL) OR\n     (state='Ordered' AND lease IS NOT NULL AND lease_until_utc IS NOT NULL AND lease_until_utc > updated_at_utc))");
    }
}
