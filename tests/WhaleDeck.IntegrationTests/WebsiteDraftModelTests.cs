using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using WhaleDeck.Domain.Entities;
using WhaleDeck.Infrastructure.Persistence;

namespace WhaleDeck.IntegrationTests;

public sealed class WebsiteDraftModelTests
{
    [Fact]
    public void DraftCatalogHasTypedBindingsImmutableRevisionsAndAnAdditiveMigration()
    {
        using var db = new PlatformDbContext(new DbContextOptionsBuilder<PlatformDbContext>()
            .UseNpgsql("Host=localhost;Database=model_only;Username=model_only").Options);
        var site = db.Model.FindEntityType(typeof(WebsiteDraftRecord))!;
        Assert.Equal("website_drafts", site.GetTableName());
        Assert.Contains(site.GetForeignKeys(), key => key.PrincipalEntityType.ClrType == typeof(ManagedResource));
        Assert.True(site.FindProperty(nameof(WebsiteDraftRecord.Version))!.IsConcurrencyToken);
        Assert.NotNull(db.Model.FindEntityType(typeof(WebsiteDraftListener))!.FindPrimaryKey());
        Assert.NotNull(db.Model.FindEntityType(typeof(WebsiteDraftHostname))!.FindPrimaryKey());
        var revisions = db.Model.FindEntityType(typeof(WebsiteDraftRevision))!;
        Assert.Equal("text", revisions.FindProperty(nameof(WebsiteDraftRevision.SnapshotJson))!.GetColumnType());
        Assert.Contains(revisions.GetIndexes(), index => index.IsUnique &&
            index.Properties.Select(property => property.Name).SequenceEqual(["ActorSubject", "IdempotencyKey"]));
        var assembly = db.GetService<IMigrationsAssembly>();
        var entry = Assert.Single(assembly.Migrations, pair => pair.Key.EndsWith("_WebsiteDraftCatalog", StringComparison.Ordinal));
        var migration = assembly.CreateMigration(entry.Value, db.Database.ProviderName!);
        Assert.Equal(5, migration.UpOperations.OfType<CreateTableOperation>().Count());
        Assert.DoesNotContain(migration.UpOperations, operation => operation is DropTableOperation or DropColumnOperation or DeleteDataOperation);
        Assert.All(migration.UpOperations.OfType<CreateTableOperation>(), table => Assert.StartsWith("website_", table.Name, StringComparison.Ordinal));
        var sql = Assert.Single(migration.UpOperations.OfType<SqlOperation>()).Sql;
        foreach (var required in new[] { "pg_advisory_xact_lock(41307401)", "website_draft_revision_immutable",
                     "website_draft_resource_binding_required", "website_draft_identity_or_version_immutable",
                     "DEFERRABLE INITIALLY DEFERRED", "snapshot->'routing'->'listeners' = listeners", "website_catalog_epoch_monotonic" })
            Assert.Contains(required, sql, StringComparison.Ordinal);
        Assert.DoesNotContain("SECURITY DEFINER", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("website_draft_downgrade_requires_empty_tables", Assert.IsType<SqlOperation>(migration.DownOperations[0]).Sql);
        Assert.False(db.Database.HasPendingModelChanges());
    }
}
