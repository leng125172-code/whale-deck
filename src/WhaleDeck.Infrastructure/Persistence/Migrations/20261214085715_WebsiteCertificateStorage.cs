using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace WhaleDeck.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class WebsiteCertificateStorage : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "website_certificates",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                owner_subject = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false, collation: "C"),
                display_name = table.Column<string>(type: "character varying(96)", maxLength: 96, nullable: false),
                origin = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                state = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                version = table.Column<long>(type: "bigint", nullable: false),
                certificate_chain_pem = table.Column<string>(type: "text", nullable: false),
                information_json = table.Column<string>(type: "text", nullable: false),
                public_sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                protected_key = table.Column<byte[]>(type: "bytea", nullable: true),
                created_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_website_certificates", x => x.id);
                table.UniqueConstraint("AK_website_certificates_owner_subject_id", x => new { x.owner_subject, x.id });
                table.CheckConstraint("ck_website_certificate_identity", "id <> '00000000-0000-0000-0000-000000000000'::uuid AND length(btrim(owner_subject)) > 0 AND length(btrim(display_name)) > 0 AND version >= 1");
                table.CheckConstraint("ck_website_certificate_public", "octet_length(certificate_chain_pem) BETWEEN 1 AND 1048576 AND octet_length(information_json) BETWEEN 1 AND 65536\nAND jsonb_typeof(information_json::jsonb) = 'object'\nAND public_sha256 = encode(sha256(convert_to(certificate_chain_pem || E'\\n' || information_json,'UTF8')),'hex')");
                table.CheckConstraint("ck_website_certificate_state", "origin IN ('Imported','SelfSigned') AND updated_at_utc >= created_at_utc AND\n((state = 'Active' AND octet_length(protected_key) BETWEEN 1 AND 32768) OR (state = 'Deleted' AND protected_key IS NULL)) IS TRUE");
            });

        migrationBuilder.CreateTable(
            name: "website_certificate_changes",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                certificate_id = table.Column<Guid>(type: "uuid", nullable: false),
                owner_subject = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false, collation: "C"),
                idempotency_key = table.Column<Guid>(type: "uuid", nullable: false),
                login_binding = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                request_sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                snapshot_json = table.Column<string>(type: "text", nullable: false),
                created_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_website_certificate_changes", x => x.id);
                table.CheckConstraint("ck_website_certificate_change", "id <> '00000000-0000-0000-0000-000000000000'::uuid AND idempotency_key <> '00000000-0000-0000-0000-000000000000'::uuid\nAND login_binding ~ '^[a-fA-F0-9]{64}$' AND request_sha256 ~ '^[a-f0-9]{64}$'\nAND octet_length(snapshot_json) BETWEEN 1 AND 131072 AND jsonb_typeof(snapshot_json::jsonb) = 'object'");
                table.ForeignKey(
                    name: "FK_website_certificate_changes_website_certificates_owner_subj~",
                    columns: x => new { x.owner_subject, x.certificate_id },
                    principalTable: "website_certificates",
                    principalColumns: ["owner_subject", "id"],
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_website_certificate_changes_owner_subject_certificate_id",
            table: "website_certificate_changes",
            columns: ["owner_subject", "certificate_id"]);

        migrationBuilder.CreateIndex(
            name: "IX_website_certificate_changes_owner_subject_idempotency_key",
            table: "website_certificate_changes",
            columns: ["owner_subject", "idempotency_key"],
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_website_certificates_owner_subject_state_id",
            table: "website_certificates",
            columns: ["owner_subject", "state", "id"]);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DO $$ BEGIN
                IF EXISTS (SELECT 1 FROM website_certificates) OR EXISTS (SELECT 1 FROM website_certificate_changes) THEN
                    RAISE EXCEPTION 'website_certificate_downgrade_requires_empty_history';
                END IF;
            END $$;
            """);
        migrationBuilder.DropTable(
            name: "website_certificate_changes");

        migrationBuilder.DropTable(
            name: "website_certificates");
    }
}
