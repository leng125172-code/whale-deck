using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace WhaleDeck.Infrastructure.Persistence.Migrations;
/// <inheritdoc />
public partial class WebsiteCertificateRevocations : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "website_certificate_revocations",
            columns: table => new
            {
                owner_subject = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false, collation: "C"),
                fingerprint = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false, collation: "C"),
                certificate_id = table.Column<Guid>(type: "uuid", nullable: false),
                certificate_version = table.Column<long>(type: "bigint", nullable: false),
                observed_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_website_certificate_revocations", x => new { x.owner_subject, x.fingerprint });
                table.CheckConstraint("ck_website_revocation", "fingerprint ~ '^[a-f0-9]{64}$' AND certificate_version > 0");
                table.ForeignKey(
                    name: "FK_website_certificate_revocations_website_certificates_owner_~",
                    columns: x => new { x.owner_subject, x.certificate_id },
                    principalTable: "website_certificates",
                    principalColumns: ["owner_subject", "id"],
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_website_certificate_revocations_owner_subject_certificate_id",
            table: "website_certificate_revocations",
            columns: ["owner_subject", "certificate_id"]);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            LOCK TABLE website_certificate_revocations IN ACCESS EXCLUSIVE MODE;
            DO $$ BEGIN
                IF EXISTS (SELECT FROM website_certificate_revocations) THEN
                    RAISE EXCEPTION 'website_revocation_downgrade_requires_empty_history';
                END IF;
            END $$;
            """);
        migrationBuilder.DropTable(
            name: "website_certificate_revocations");
    }
}
