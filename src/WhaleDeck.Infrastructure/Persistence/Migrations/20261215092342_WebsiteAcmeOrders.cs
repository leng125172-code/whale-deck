using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace WhaleDeck.Infrastructure.Persistence.Migrations;
/// <inheritdoc />
public partial class WebsiteAcmeOrders : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "website_acme_accounts",
            columns: table => new
            {
                owner_subject = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false, collation: "C"),
                authority = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false, collation: "C"),
                protected_key = table.Column<byte[]>(type: "bytea", nullable: false),
                created_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_website_acme_accounts", x => new { x.owner_subject, x.authority });
                table.CheckConstraint("ck_acme_account", "length(btrim(owner_subject)) > 0 AND length(btrim(authority)) > 0\nAND octet_length(protected_key) BETWEEN 1 AND 4096");
            });

        migrationBuilder.CreateTable(
            name: "website_acme_orders",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                owner_subject = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false, collation: "C"),
                authority = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false, collation: "C"),
                certificate_id = table.Column<Guid>(type: "uuid", nullable: false),
                request_sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false, collation: "C"),
                protected_request = table.Column<byte[]>(type: "bytea", nullable: false),
                protected_key = table.Column<byte[]>(type: "bytea", nullable: false),
                protected_order = table.Column<byte[]>(type: "bytea", nullable: true),
                protected_chain = table.Column<byte[]>(type: "bytea", nullable: true),
                state = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                lease = table.Column<Guid>(type: "uuid", nullable: true),
                lease_until_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                created_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_website_acme_orders", x => new { x.owner_subject, x.id });
                table.CheckConstraint("ck_acme_order", "id <> '00000000-0000-0000-0000-000000000000'::uuid AND certificate_id <> '00000000-0000-0000-0000-000000000000'::uuid\nAND request_sha256 ~ '^[a-f0-9]{64}$' AND updated_at_utc >= created_at_utc\nAND octet_length(protected_request) BETWEEN 1 AND 16384 AND octet_length(protected_key) BETWEEN 1 AND 4096\nAND (protected_order IS NULL OR octet_length(protected_order) BETWEEN 1 AND 16384)\nAND (protected_chain IS NULL OR octet_length(protected_chain) BETWEEN 1 AND 1100000)");
                table.CheckConstraint("ck_acme_state", "((state='Submitting' AND protected_order IS NULL AND protected_chain IS NULL)\nOR (state='Ordered' AND protected_order IS NOT NULL AND protected_chain IS NULL)\nOR (state='Issued' AND protected_order IS NOT NULL AND protected_chain IS NOT NULL))\nAND ((lease IS NULL AND lease_until_utc IS NULL) OR\n     (state='Ordered' AND lease IS NOT NULL AND lease_until_utc IS NOT NULL AND lease_until_utc > updated_at_utc))");
                table.ForeignKey(
                    name: "FK_website_acme_orders_website_acme_accounts_owner_subject_aut~",
                    columns: x => new { x.owner_subject, x.authority },
                    principalTable: "website_acme_accounts",
                    principalColumns: ["owner_subject", "authority"],
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_website_acme_orders_owner_subject_authority",
            table: "website_acme_orders",
            columns: ["owner_subject", "authority"]);

        migrationBuilder.CreateIndex(
            name: "IX_website_acme_orders_owner_subject_certificate_id",
            table: "website_acme_orders",
            columns: ["owner_subject", "certificate_id"],
            unique: true,
            filter: "state <> 'Issued'");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            LOCK TABLE website_acme_accounts, website_acme_orders IN ACCESS EXCLUSIVE MODE;
            DO $$ BEGIN
                IF EXISTS (SELECT FROM website_acme_accounts) OR EXISTS (SELECT FROM website_acme_orders) THEN
                    RAISE EXCEPTION 'website_acme_downgrade_requires_empty_history';
                END IF;
            END $$;
            """);
        migrationBuilder.DropTable(
            name: "website_acme_orders");

        migrationBuilder.DropTable(
            name: "website_acme_accounts");
    }
}
