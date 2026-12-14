using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace WhaleDeck.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class WebsiteDraftTlsSelection : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<Guid>(
            name: "certificate_id",
            table: "website_drafts",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "certificate_public_sha256",
            table: "website_drafts",
            type: "character varying(64)",
            maxLength: 64,
            nullable: true);

        migrationBuilder.AddColumn<long>(
            name: "certificate_version",
            table: "website_drafts",
            type: "bigint",
            nullable: true);

        migrationBuilder.AddColumn<bool>(
            name: "uses_tls",
            table: "website_draft_listeners",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.CreateIndex(
            name: "IX_website_drafts_owner_subject_certificate_id",
            table: "website_drafts",
            columns: ["owner_subject", "certificate_id"]);

        migrationBuilder.AddCheckConstraint(
            name: "ck_website_draft_tls",
            table: "website_drafts",
            sql: "((certificate_id IS NULL AND certificate_version IS NULL AND certificate_public_sha256 IS NULL) OR\n (certificate_id IS NOT NULL AND certificate_id <> '00000000-0000-0000-0000-000000000000'::uuid\n  AND certificate_version >= 1 AND certificate_public_sha256 ~ '^[a-f0-9]{64}$')) IS TRUE");

        migrationBuilder.AddForeignKey(
            name: "FK_website_drafts_website_certificates_owner_subject_certifica~",
            table: "website_drafts",
            columns: ["owner_subject", "certificate_id"],
            principalTable: "website_certificates",
            principalColumns: ["owner_subject", "id"],
            onDelete: ReferentialAction.Restrict);
        migrationBuilder.Sql(WebsiteDraftTlsSql.Create);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(WebsiteDraftTlsSql.GuardDown);
        migrationBuilder.Sql(WebsiteDraftTlsSql.Drop);
        migrationBuilder.DropForeignKey(
            name: "FK_website_drafts_website_certificates_owner_subject_certifica~",
            table: "website_drafts");

        migrationBuilder.DropIndex(
            name: "IX_website_drafts_owner_subject_certificate_id",
            table: "website_drafts");

        migrationBuilder.DropCheckConstraint(
            name: "ck_website_draft_tls",
            table: "website_drafts");

        migrationBuilder.DropColumn(
            name: "certificate_id",
            table: "website_drafts");

        migrationBuilder.DropColumn(
            name: "certificate_public_sha256",
            table: "website_drafts");

        migrationBuilder.DropColumn(
            name: "certificate_version",
            table: "website_drafts");

        migrationBuilder.DropColumn(
            name: "uses_tls",
            table: "website_draft_listeners");
    }
}
