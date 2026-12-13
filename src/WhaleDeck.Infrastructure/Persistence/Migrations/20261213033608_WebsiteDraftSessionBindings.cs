using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace WhaleDeck.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class WebsiteDraftSessionBindings : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropCheckConstraint(
            name: "ck_website_draft_revision_identity",
            table: "website_draft_revisions");

        migrationBuilder.AddCheckConstraint(
            name: "ck_website_draft_revision_identity",
            table: "website_draft_revisions",
            sql: "id <> '00000000-0000-0000-0000-000000000000'::uuid AND idempotency_key <> '00000000-0000-0000-0000-000000000000'::uuid AND length(btrim(actor_subject)) > 0 AND login_binding ~ '^[a-fA-F0-9]{64}$'");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DO $$ BEGIN
                IF EXISTS (SELECT 1 FROM website_draft_revisions) THEN
                    RAISE EXCEPTION 'website_draft_session_binding_downgrade_requires_empty_history';
                END IF;
            END $$;
            """);
        migrationBuilder.DropCheckConstraint(
            name: "ck_website_draft_revision_identity",
            table: "website_draft_revisions");

        migrationBuilder.AddCheckConstraint(
            name: "ck_website_draft_revision_identity",
            table: "website_draft_revisions",
            sql: "id <> '00000000-0000-0000-0000-000000000000'::uuid AND idempotency_key <> '00000000-0000-0000-0000-000000000000'::uuid AND length(btrim(actor_subject)) > 0 AND login_binding ~ '^[a-f0-9]{64}$'");
    }
}
