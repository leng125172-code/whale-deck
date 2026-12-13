using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using WhaleDeck.Domain.Entities;
using WhaleDeck.Infrastructure.Persistence;

namespace WhaleDeck.IntegrationTests;

public sealed class WebsitePublicationModelTests
{
    [Fact]
    public void PublicationMigrationIsAdditiveGuardedAndAllReferencesRestrictDeletion()
    {
        using var db = new PlatformDbContext(new DbContextOptionsBuilder<PlatformDbContext>()
            .UseNpgsql("Host=localhost;Database=model_only;Username=model_only").Options);
        Assert.False(db.Database.HasPendingModelChanges());
        var assembly = db.GetService<IMigrationsAssembly>();
        var entry = Assert.Single(assembly.Migrations, pair => pair.Key.EndsWith("_WebsitePublicationIntents", StringComparison.Ordinal));
        var migration = assembly.CreateMigration(entry.Value, db.Database.ProviderName!);
        Assert.Equal(4, migration.UpOperations.OfType<CreateTableOperation>().Count());
        Assert.DoesNotContain(migration.UpOperations, operation => operation is DropTableOperation or DropColumnOperation or DeleteDataOperation);
        var sql = Assert.Single(migration.UpOperations.OfType<SqlOperation>());
        Assert.Contains("ux_website_publication_active_host", sql.Sql, StringComparison.Ordinal);
        Assert.Contains("website_publication_confirmed_host_required", sql.Sql, StringComparison.Ordinal);
        Assert.DoesNotContain("SECURITY DEFINER", sql.Sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("website_publication_downgrade_requires_empty_history", Assert.IsType<SqlOperation>(migration.DownOperations[0]).Sql);
        foreach (var type in new[] { typeof(WebsitePublishedSite), typeof(WebsitePublicationIntent), typeof(WebsitePublicationEvent), typeof(WebsitePublicationHost) })
            Assert.All(db.Model.FindEntityType(type)!.GetForeignKeys(), key => Assert.Equal(DeleteBehavior.Restrict, key.DeleteBehavior));
    }
}
