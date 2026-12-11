using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace WhaleDeck.Infrastructure.Persistence.Migrations;
/// <inheritdoc />
public partial class AiProviderRegistry : Migration
{
    private static readonly string[] OwnerIdColumns = ["owner_subject", "id"];
    private static readonly string[] OwnerProviderColumns = ["owner_subject", "provider_id"];
    private static readonly string[] OwnerConnectionColumns = ["owner_subject", "connection_id"];
    private static readonly string[] OwnerModelColumns = ["owner_subject", "model_id"];
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "ai_provider_registries",
            columns: table => new
            {
                owner_subject = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                version = table.Column<long>(type: "bigint", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ai_provider_registries", x => x.owner_subject);
                table.CheckConstraint("ck_ai_registry_version", "version > 0");
            });

        migrationBuilder.CreateTable(
            name: "ai_providers",
            columns: table => new
            {
                owner_subject = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                version = table.Column<long>(type: "bigint", nullable: false),
                definition_json = table.Column<string>(type: "jsonb", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ai_providers", x => new { x.owner_subject, x.id });
                table.CheckConstraint("ck_ai_provider_payload", "octet_length(definition_json::text) <= 16384");
                table.CheckConstraint("ck_ai_provider_version", "version > 0");
                table.ForeignKey(
                    name: "FK_ai_providers_ai_provider_registries_owner_subject",
                    column: x => x.owner_subject,
                    principalTable: "ai_provider_registries",
                    principalColumn: "owner_subject",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "ai_provider_connections",
            columns: table => new
            {
                owner_subject = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                provider_id = table.Column<Guid>(type: "uuid", nullable: false),
                version = table.Column<long>(type: "bigint", nullable: false),
                definition_json = table.Column<string>(type: "jsonb", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ai_provider_connections", x => new { x.owner_subject, x.id });
                table.CheckConstraint("ck_ai_connection_payload", "octet_length(definition_json::text) <= 16384");
                table.CheckConstraint("ck_ai_connection_version", "version > 0");
                table.ForeignKey(
                    name: "FK_ai_provider_connections_ai_providers_owner_subject_provider~",
                    columns: x => new { x.owner_subject, x.provider_id },
                    principalTable: "ai_providers",
                    principalColumns: OwnerIdColumns,
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "ai_provider_credentials",
            columns: table => new
            {
                owner_subject = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                connection_id = table.Column<Guid>(type: "uuid", nullable: false),
                protected_value = table.Column<byte[]>(type: "bytea", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ai_provider_credentials", x => new { x.owner_subject, x.connection_id });
                table.CheckConstraint("ck_ai_credential_bytes", "octet_length(protected_value) BETWEEN 1 AND 65536");
                table.ForeignKey(
                    name: "FK_ai_provider_credentials_ai_provider_connections_owner_subje~",
                    columns: x => new { x.owner_subject, x.connection_id },
                    principalTable: "ai_provider_connections",
                    principalColumns: OwnerIdColumns,
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "ai_provider_models",
            columns: table => new
            {
                owner_subject = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                id = table.Column<Guid>(type: "uuid", nullable: false),
                connection_id = table.Column<Guid>(type: "uuid", nullable: false),
                version = table.Column<long>(type: "bigint", nullable: false),
                definition_json = table.Column<string>(type: "jsonb", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ai_provider_models", x => new { x.owner_subject, x.id });
                table.CheckConstraint("ck_ai_model_payload", "octet_length(definition_json::text) <= 16384");
                table.CheckConstraint("ck_ai_model_version", "version > 0");
                table.ForeignKey(
                    name: "FK_ai_provider_models_ai_provider_connections_owner_subject_co~",
                    columns: x => new { x.owner_subject, x.connection_id },
                    principalTable: "ai_provider_connections",
                    principalColumns: OwnerIdColumns,
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "ai_provider_purposes",
            columns: table => new
            {
                owner_subject = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                purpose = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                model_id = table.Column<Guid>(type: "uuid", nullable: false),
                version = table.Column<long>(type: "bigint", nullable: false),
                definition_json = table.Column<string>(type: "jsonb", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ai_provider_purposes", x => new { x.owner_subject, x.purpose });
                table.CheckConstraint("ck_ai_purpose_payload", "octet_length(definition_json::text) <= 4096");
                table.CheckConstraint("ck_ai_purpose_version", "version > 0");
                table.ForeignKey(
                    name: "FK_ai_provider_purposes_ai_provider_models_owner_subject_model~",
                    columns: x => new { x.owner_subject, x.model_id },
                    principalTable: "ai_provider_models",
                    principalColumns: OwnerIdColumns,
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_ai_provider_connections_owner_subject_provider_id",
            table: "ai_provider_connections",
            columns: OwnerProviderColumns);

        migrationBuilder.CreateIndex(
            name: "IX_ai_provider_models_owner_subject_connection_id",
            table: "ai_provider_models",
            columns: OwnerConnectionColumns);

        migrationBuilder.CreateIndex(
            name: "IX_ai_provider_purposes_owner_subject_model_id",
            table: "ai_provider_purposes",
            columns: OwnerModelColumns);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "ai_provider_credentials");

        migrationBuilder.DropTable(
            name: "ai_provider_purposes");

        migrationBuilder.DropTable(
            name: "ai_provider_models");

        migrationBuilder.DropTable(
            name: "ai_provider_connections");

        migrationBuilder.DropTable(
            name: "ai_providers");

        migrationBuilder.DropTable(
            name: "ai_provider_registries");
    }
}
