using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace WhaleDeck.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class WorkspaceArchiveHistory : Migration
{
    private static readonly string[] HistoryColumns = ["workspace_id", "finished_at_utc", "id"];

    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateIndex(
            name: "ix_workspace_archive_history",
            table: "development_workspace_archives",
            columns: HistoryColumns,
            filter: "finished_at_utc IS NOT NULL");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "ix_workspace_archive_history",
            table: "development_workspace_archives");
    }
}
