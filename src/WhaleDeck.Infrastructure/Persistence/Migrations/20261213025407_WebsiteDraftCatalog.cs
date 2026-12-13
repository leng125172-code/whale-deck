using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace WhaleDeck.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class WebsiteDraftCatalog : Migration
{
    private static readonly string[] CatalogColumns = ["id", "revision"];
    private static readonly string[] ListenerColumns = ["address", "port"];
    private static readonly string[] IdempotencyColumns = ["actor_subject", "idempotency_key"];
    private static readonly string[] RevisionColumns = ["site_id", "site_version"];
    private static readonly string[] OwnerColumns = ["owner_subject", "created_at_utc", "id"];
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "website_catalog_state",
            columns: table => new
            {
                id = table.Column<int>(type: "integer", nullable: false),
                revision = table.Column<long>(type: "bigint", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_website_catalog_state", x => x.id);
                table.CheckConstraint("ck_website_catalog_singleton", "id = 1 AND revision >= 0");
            });

        migrationBuilder.CreateTable(
            name: "website_drafts",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                owner_subject = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false, collation: "C"),
                content_root_id = table.Column<string>(type: "character varying(96)", maxLength: 96, nullable: false, collation: "C"),
                display_name = table.Column<string>(type: "character varying(96)", maxLength: 96, nullable: false),
                is_default = table.Column<bool>(type: "boolean", nullable: false),
                state = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                version = table.Column<long>(type: "bigint", nullable: false),
                catalog_revision = table.Column<long>(type: "bigint", nullable: false),
                created_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                deleted_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_website_drafts", x => x.id);
                table.CheckConstraint("ck_website_draft_identity", "id <> '00000000-0000-0000-0000-000000000000'::uuid AND length(btrim(owner_subject)) > 0 AND content_root_id ~ '^[a-z0-9][a-z0-9._-]{0,95}$'");
                table.CheckConstraint("ck_website_draft_name", "length(btrim(display_name)) > 0 AND display_name !~ '[[:cntrl:]]'");
                table.CheckConstraint("ck_website_draft_state", "(updated_at_utc >= created_at_utc AND\n  ((state = 'Draft' AND deleted_at_utc IS NULL) OR\n   (state = 'DeletedDraft' AND deleted_at_utc = updated_at_utc))) IS TRUE");
                table.CheckConstraint("ck_website_draft_version", "version >= 1 AND catalog_revision >= 1");
                table.ForeignKey(
                    name: "FK_website_drafts_managed_resources_id",
                    column: x => x.id,
                    principalTable: "managed_resources",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "website_draft_hostnames",
            columns: table => new
            {
                site_id = table.Column<Guid>(type: "uuid", nullable: false),
                name = table.Column<string>(type: "character varying(253)", maxLength: 253, nullable: false, collation: "C")
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_website_draft_hostnames", x => new { x.site_id, x.name });
                table.CheckConstraint("ck_website_draft_hostname", "length(name) BETWEEN 1 AND 253 AND name = lower(name)\nAND name !~ '[^a-z0-9.\\[\\]:-]'");
                table.ForeignKey(
                    name: "FK_website_draft_hostnames_website_drafts_site_id",
                    column: x => x.site_id,
                    principalTable: "website_drafts",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "website_draft_listeners",
            columns: table => new
            {
                site_id = table.Column<Guid>(type: "uuid", nullable: false),
                address = table.Column<string>(type: "character varying(45)", maxLength: 45, nullable: false, collation: "C"),
                port = table.Column<int>(type: "integer", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_website_draft_listeners", x => new { x.site_id, x.address, x.port });
                table.CheckConstraint("ck_website_draft_listener", "port BETWEEN 1 AND 65535 AND address ~ '^[0-9a-f:.]{2,45}$' AND family(address::inet) IN (4,6)");
                table.ForeignKey(
                    name: "FK_website_draft_listeners_website_drafts_site_id",
                    column: x => x.site_id,
                    principalTable: "website_drafts",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "website_draft_revisions",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                site_id = table.Column<Guid>(type: "uuid", nullable: false),
                idempotency_key = table.Column<Guid>(type: "uuid", nullable: false),
                actor_subject = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false, collation: "C"),
                login_binding = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                trace_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                action = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                previous_version = table.Column<long>(type: "bigint", nullable: false),
                site_version = table.Column<long>(type: "bigint", nullable: false),
                catalog_revision = table.Column<long>(type: "bigint", nullable: false),
                request_sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                snapshot_json = table.Column<string>(type: "text", nullable: false),
                snapshot_sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                created_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_website_draft_revisions", x => x.id);
                table.CheckConstraint("ck_website_draft_revision_action", "site_version = previous_version + 1 AND catalog_revision >= 1 AND\n((action = 'Create' AND previous_version = 0) OR\n (action IN ('Replace','DeleteDraft') AND previous_version >= 1))");
                table.CheckConstraint("ck_website_draft_revision_identity", "id <> '00000000-0000-0000-0000-000000000000'::uuid AND idempotency_key <> '00000000-0000-0000-0000-000000000000'::uuid AND length(btrim(actor_subject)) > 0 AND login_binding ~ '^[a-f0-9]{64}$'");
                table.CheckConstraint("ck_website_draft_revision_snapshot", "octet_length(snapshot_json) BETWEEN 1 AND 32768 AND jsonb_typeof(snapshot_json::jsonb) = 'object'\nAND request_sha256 ~ '^[a-f0-9]{64}$'\nAND snapshot_sha256 = encode(sha256(convert_to(snapshot_json,'UTF8')),'hex')");
                table.ForeignKey(
                    name: "FK_website_draft_revisions_website_drafts_site_id",
                    column: x => x.site_id,
                    principalTable: "website_drafts",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.InsertData(
            table: "website_catalog_state",
            columns: CatalogColumns,
            values: new object[] { 1, 0L });

        migrationBuilder.CreateIndex(
            name: "IX_website_draft_hostnames_name",
            table: "website_draft_hostnames",
            column: "name");

        migrationBuilder.CreateIndex(
            name: "IX_website_draft_listeners_address_port",
            table: "website_draft_listeners",
            columns: ListenerColumns);

        migrationBuilder.CreateIndex(
            name: "IX_website_draft_revisions_actor_subject_idempotency_key",
            table: "website_draft_revisions",
            columns: IdempotencyColumns,
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_website_draft_revisions_catalog_revision",
            table: "website_draft_revisions",
            column: "catalog_revision",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_website_draft_revisions_site_id_site_version",
            table: "website_draft_revisions",
            columns: RevisionColumns,
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_website_drafts_owner_subject_created_at_utc_id",
            table: "website_drafts",
            columns: OwnerColumns);
        migrationBuilder.Sql(WebsiteDraftSql.Create);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(WebsiteDraftSql.GuardDown);
        migrationBuilder.Sql(WebsiteDraftSql.Drop);
        migrationBuilder.DropTable(
            name: "website_catalog_state");

        migrationBuilder.DropTable(
            name: "website_draft_hostnames");

        migrationBuilder.DropTable(
            name: "website_draft_listeners");

        migrationBuilder.DropTable(
            name: "website_draft_revisions");

        migrationBuilder.DropTable(
            name: "website_drafts");
    }
}
