using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace WhaleDeck.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class WebsitePublicationIntents : Migration
{
    private static readonly string[] Columns1 = [ "id", "active_intent_id", "content_root_id", "generation", "host_resource_id", "published_version", "runtime_instance_id", "topology_sha256", "version"];
    private static readonly string[] Columns2 = [ "actor_subject", "idempotency_key"];
    private static readonly string[] Columns3 = [ "state", "created_at_utc"];

    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "website_publication_intents",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                site_id = table.Column<Guid>(type: "uuid", nullable: false),
                draft_revision_id = table.Column<Guid>(type: "uuid", nullable: false),
                idempotency_key = table.Column<Guid>(type: "uuid", nullable: false),
                actor_subject = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false, collation: "C"),
                login_binding = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false, collation: "C"),
                trace_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                action = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                request_sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                host_resource_id = table.Column<string>(type: "character varying(96)", maxLength: 96, nullable: false, collation: "C"),
                content_root_id = table.Column<string>(type: "character varying(96)", maxLength: 96, nullable: false, collation: "C"),
                runtime_instance_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                topology_sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                expected_host_version = table.Column<long>(type: "bigint", nullable: false),
                expected_published_version = table.Column<long>(type: "bigint", nullable: false),
                previous_generation = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                target_generation = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                allocation_json = table.Column<string>(type: "text", nullable: false),
                before_json = table.Column<string>(type: "text", nullable: false),
                before_sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                target_json = table.Column<string>(type: "text", nullable: false),
                target_sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                state = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                version = table.Column<long>(type: "bigint", nullable: false),
                lease_token = table.Column<Guid>(type: "uuid", nullable: true),
                lease_expires_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                created_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                root_started_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                completed_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                result_code = table.Column<string>(type: "character varying(96)", maxLength: 96, nullable: true),
                evidence_json = table.Column<string>(type: "text", nullable: true),
                evidence_sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_website_publication_intents", x => x.id);
                table.CheckConstraint("ck_website_publication_evidence", "((evidence_json IS NULL AND evidence_sha256 IS NULL AND state IN ('Queued','Executing','Cancelled')) OR\n(octet_length(evidence_json) BETWEEN 2 AND 16384 AND jsonb_typeof(evidence_json::jsonb) = 'object'\n  AND evidence_sha256 = encode(sha256(convert_to(evidence_json,'UTF8')),'hex') AND state IN ('Unknown','Applied','Restored'))) IS TRUE");
                table.CheckConstraint("ck_website_publication_intent_identity", "id <> '00000000-0000-0000-0000-000000000000'::uuid AND idempotency_key <> '00000000-0000-0000-0000-000000000000'::uuid\nAND length(btrim(actor_subject)) > 0 AND login_binding ~ '^[A-F0-9]{64}$' AND length(trace_id) > 0\nAND host_resource_id ~ '^[a-z0-9][a-z0-9._-]{0,95}$' AND content_root_id ~ '^[a-z0-9][a-z0-9._-]{0,95}$'\nAND runtime_instance_id ~ '^[a-f0-9]{64}$' AND topology_sha256 ~ '^[a-f0-9]{64}$'\nAND expected_host_version >= 0 AND expected_published_version >= 0 AND action IN ('Publish','Unpublish')");
                table.CheckConstraint("ck_website_publication_intent_snapshots", "request_sha256 ~ '^[a-f0-9]{64}$' AND previous_generation ~ '^[a-f0-9]{64}$' AND target_generation ~ '^[a-f0-9]{64}$'\nAND octet_length(before_json) BETWEEN 2 AND 4194304 AND jsonb_typeof(before_json::jsonb) = 'array'\nAND octet_length(target_json) BETWEEN 2 AND 4194304 AND jsonb_typeof(target_json::jsonb) = 'array'\nAND before_sha256 = encode(sha256(convert_to(before_json,'UTF8')),'hex')\nAND target_sha256 = encode(sha256(convert_to(target_json,'UTF8')),'hex')\nAND octet_length(allocation_json) BETWEEN 2 AND 16384 AND jsonb_typeof(allocation_json::jsonb) = 'array'");
                table.CheckConstraint("ck_website_publication_intent_state", "(version >= 0 AND\n  ((state = 'Queued' AND root_started_at_utc IS NULL AND completed_at_utc IS NULL AND lease_token IS NULL AND lease_expires_at_utc IS NULL)\n   OR (state IN ('Executing','Unknown') AND root_started_at_utc >= created_at_utc AND completed_at_utc IS NULL AND lease_token IS NOT NULL AND lease_expires_at_utc > root_started_at_utc)\n   OR (state IN ('Applied','Restored') AND root_started_at_utc >= created_at_utc AND completed_at_utc >= root_started_at_utc AND lease_token IS NOT NULL)\n   OR (state = 'Cancelled' AND root_started_at_utc IS NULL AND completed_at_utc >= created_at_utc AND lease_token IS NULL))) IS TRUE");
                table.ForeignKey(
                    name: "FK_website_publication_intents_operation_jobs_id",
                    column: x => x.id,
                    principalTable: "operation_jobs",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_website_publication_intents_website_draft_revisions_draft_r~",
                    column: x => x.draft_revision_id,
                    principalTable: "website_draft_revisions",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_website_publication_intents_website_drafts_site_id",
                    column: x => x.site_id,
                    principalTable: "website_drafts",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "website_publication_events",
            columns: table => new
            {
                intent_id = table.Column<Guid>(type: "uuid", nullable: false),
                sequence = table.Column<long>(type: "bigint", nullable: false),
                state = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                message_code = table.Column<string>(type: "character varying(96)", maxLength: 96, nullable: false),
                request_sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                evidence_sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                created_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_website_publication_events", x => new { x.intent_id, x.sequence });
                table.CheckConstraint("ck_website_publication_event", "sequence >= 0 AND request_sha256 ~ '^[a-f0-9]{64}$' AND (evidence_sha256 IS NULL OR evidence_sha256 ~ '^[a-f0-9]{64}$')");
                table.ForeignKey(
                    name: "FK_website_publication_events_website_publication_intents_inte~",
                    column: x => x.intent_id,
                    principalTable: "website_publication_intents",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "website_publication_host",
            columns: table => new
            {
                id = table.Column<int>(type: "integer", nullable: false),
                version = table.Column<long>(type: "bigint", nullable: false),
                published_version = table.Column<long>(type: "bigint", nullable: false),
                generation = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                host_resource_id = table.Column<string>(type: "character varying(96)", maxLength: 96, nullable: true),
                content_root_id = table.Column<string>(type: "character varying(96)", maxLength: 96, nullable: true),
                runtime_instance_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                topology_sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                active_intent_id = table.Column<Guid>(type: "uuid", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_website_publication_host", x => x.id);
                table.CheckConstraint("ck_website_publication_host", "id = 1 AND version >= 0 AND published_version >= 0 AND generation ~ '^[a-f0-9]{64}$'");
                table.CheckConstraint("ck_website_publication_host_runtime", "((host_resource_id IS NULL AND content_root_id IS NULL AND runtime_instance_id IS NULL AND topology_sha256 IS NULL AND active_intent_id IS NULL AND published_version = 0)\nOR (host_resource_id ~ '^[a-z0-9][a-z0-9._-]{0,95}$' AND content_root_id ~ '^[a-z0-9][a-z0-9._-]{0,95}$'\n  AND runtime_instance_id ~ '^[a-f0-9]{64}$' AND topology_sha256 ~ '^[a-f0-9]{64}$')) IS TRUE");
                table.ForeignKey(
                    name: "FK_website_publication_host_website_publication_intents_active~",
                    column: x => x.active_intent_id,
                    principalTable: "website_publication_intents",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "website_published_sites",
            columns: table => new
            {
                site_id = table.Column<Guid>(type: "uuid", nullable: false),
                draft_revision_id = table.Column<Guid>(type: "uuid", nullable: false),
                last_intent_id = table.Column<Guid>(type: "uuid", nullable: false),
                version = table.Column<long>(type: "bigint", nullable: false),
                host_published_version = table.Column<long>(type: "bigint", nullable: false),
                is_active = table.Column<bool>(type: "boolean", nullable: false),
                updated_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_website_published_sites", x => x.site_id);
                table.CheckConstraint("ck_website_published_site", "version >= 1 AND host_published_version >= 1");
                table.ForeignKey(
                    name: "FK_website_published_sites_website_draft_revisions_draft_revis~",
                    column: x => x.draft_revision_id,
                    principalTable: "website_draft_revisions",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_website_published_sites_website_drafts_site_id",
                    column: x => x.site_id,
                    principalTable: "website_drafts",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_website_published_sites_website_publication_intents_last_in~",
                    column: x => x.last_intent_id,
                    principalTable: "website_publication_intents",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.InsertData(
            table: "website_publication_host",
            columns: Columns1,
            values: new object[] { 1, null, null, "0000000000000000000000000000000000000000000000000000000000000000", null, 0L, null, null, 0L });

        migrationBuilder.CreateIndex(
            name: "IX_website_publication_host_active_intent_id",
            table: "website_publication_host",
            column: "active_intent_id");

        migrationBuilder.CreateIndex(
            name: "IX_website_publication_intents_actor_subject_idempotency_key",
            table: "website_publication_intents",
            columns: Columns2,
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_website_publication_intents_draft_revision_id",
            table: "website_publication_intents",
            column: "draft_revision_id");

        migrationBuilder.CreateIndex(
            name: "IX_website_publication_intents_site_id",
            table: "website_publication_intents",
            column: "site_id");

        migrationBuilder.CreateIndex(
            name: "IX_website_publication_intents_state_created_at_utc",
            table: "website_publication_intents",
            columns: Columns3);

        migrationBuilder.CreateIndex(
            name: "IX_website_published_sites_draft_revision_id",
            table: "website_published_sites",
            column: "draft_revision_id");

        migrationBuilder.CreateIndex(
            name: "IX_website_published_sites_last_intent_id",
            table: "website_published_sites",
            column: "last_intent_id");
        migrationBuilder.Sql(WebsitePublicationSql.Create);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(WebsitePublicationSql.DownGuard);
        migrationBuilder.DropTable(
            name: "website_publication_events");

        migrationBuilder.DropTable(
            name: "website_publication_host");

        migrationBuilder.DropTable(
            name: "website_published_sites");

        migrationBuilder.DropTable(
            name: "website_publication_intents");
    }
}
