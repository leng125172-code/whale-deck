using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using WhaleDeck.Infrastructure.Persistence;

namespace WhaleDeck.IntegrationTests;

public sealed class WebsiteDraftSessionBindingModelTests
{
    [Fact]
    public void SessionConstraintUpgradeAcceptsPlatformCaseWithoutRewritingImmutableHistory()
    {
        using var db = new PlatformDbContext(new DbContextOptionsBuilder<PlatformDbContext>()
            .UseNpgsql("Host=localhost;Database=model_only;Username=model_only").Options);
        var assembly = db.GetService<IMigrationsAssembly>();
        var entry = Assert.Single(assembly.Migrations, pair => pair.Key.EndsWith("_WebsiteDraftSessionBindings", StringComparison.Ordinal));
        var migration = assembly.CreateMigration(entry.Value, db.Database.ProviderName!);
        Assert.Equal(2, migration.UpOperations.Count);
        Assert.IsType<DropCheckConstraintOperation>(migration.UpOperations[0]);
        Assert.Contains("^[a-fA-F0-9]{64}$", Assert.IsType<AddCheckConstraintOperation>(migration.UpOperations[1]).Sql);
        Assert.DoesNotContain(migration.UpOperations, operation => operation is SqlOperation or UpdateDataOperation or DeleteDataOperation);
        Assert.Contains("website_draft_session_binding_downgrade_requires_empty_history", Assert.IsType<SqlOperation>(migration.DownOperations[0]).Sql);
        Assert.False(db.Database.HasPendingModelChanges());
    }
}
