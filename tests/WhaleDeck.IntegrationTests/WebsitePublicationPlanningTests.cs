using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using WhaleDeck.Application.Services;
using WhaleDeck.Application.Sites;
using WhaleDeck.Domain.Entities;
using WhaleDeck.Infrastructure.Agent;
using WhaleDeck.Infrastructure.Persistence;

namespace WhaleDeck.IntegrationTests;

public sealed class WebsitePublicationPlanningTests
{
    [Fact]
    public void ConfirmationHasItsOwnCryptographicPurposeKeyAndOwnerBindingWithBoundedInput()
    {
        var provider = new EphemeralDataProtectionProvider(); var protector = new WebsitePublicationPlanProtector(provider);
        var claims = new WebsitePublicationPlanClaims(Guid.NewGuid(), "owner", BffSessionValidation.Binding(new string('a', 64)), new('e', 64), DateTimeOffset.UtcNow.AddMinutes(5));
        var token = protector.Sign(claims); Assert.Equal(claims, new WebsitePublicationPlanProtector(provider).Verify(token));
        Assert.Throws<ArgumentException>(() => new WebsitePublicationPlanProtector(new EphemeralDataProtectionProvider()).Verify(token));
        Assert.Throws<ArgumentException>(() => protector.Verify(provider.CreateProtector("other-purpose").Protect("{}")));
        Assert.Throws<ArgumentException>(() => protector.Verify(token[..^12]));
        Assert.Throws<ArgumentException>(() => protector.Verify(new string('a', 8193)));
        Assert.Throws<ArgumentException>(() => protector.Sign(claims with { LoginBinding = claims.LoginBinding.ToLowerInvariant() }));
        Assert.Throws<ArgumentException>(() => protector.Sign(claims with { PlanSha256 = "invalid" }));
    }

    [Fact]
    public void PolicyCopiesProtectedListenersAndCannotBeMutatedByItsConfigurationCaller()
    {
        var plan = StaticSiteRuntimePlan.Create(StaticSiteConfiguration.Create([new(Guid.NewGuid(), [new("127.0.0.1", 18080)], ["site.example"])], []));
        var runtime = WebsiteRuntimeBinding.Create("whaledeck.sites", "whaledeck.files.sites", new('f', 64), plan.TopologySha256, plan.Bindings.Select(binding => binding.Host).ToArray());
        var reserved = new[] { new SiteListener("127.0.0.1", 8080) }; var policy = new WebsitePublicationPolicy(runtime, reserved);
        reserved[0] = new("0.0.0.0", 18080); Assert.Equal(8080, policy.ProtectedListeners[0].Port);
        Assert.Throws<NotSupportedException>(() => ((IList<SiteListener>)policy.ProtectedListeners)[0] = reserved[0]);
    }

    [Fact]
    public void PlanMigrationIsAdditiveAndRefusesToDropConfirmationHistory()
    {
        using var db = new PlatformDbContext(new DbContextOptionsBuilder<PlatformDbContext>().UseNpgsql("Host=localhost;Database=model_only;Username=model_only").Options);
        Assert.False(db.Database.HasPendingModelChanges()); var assembly = db.GetService<IMigrationsAssembly>();
        var entry = Assert.Single(assembly.Migrations, pair => pair.Key.EndsWith("_WebsitePublicationPlans", StringComparison.Ordinal));
        var migration = assembly.CreateMigration(entry.Value, db.Database.ProviderName!);
        Assert.Single(migration.UpOperations.OfType<CreateTableOperation>());
        Assert.DoesNotContain(migration.UpOperations, operation => operation is DropTableOperation or DropColumnOperation or DeleteDataOperation);
        var sql = Assert.Single(migration.UpOperations.OfType<SqlOperation>()).Sql;
        Assert.Contains("website_publication_unconfirmed_intent", sql, StringComparison.Ordinal);
        Assert.Contains("DEFERRABLE INITIALLY DEFERRED", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("SECURITY DEFINER", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("website_publication_plan_downgrade_requires_empty_history", Assert.IsType<SqlOperation>(migration.DownOperations[0]).Sql);
        Assert.All(db.Model.FindEntityType(typeof(WebsitePublicationPlan))!.GetForeignKeys(), key => Assert.Equal(DeleteBehavior.Restrict, key.DeleteBehavior));
    }
}
