using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using WhaleDeck.Application.Abstractions;
using WhaleDeck.Application.Models;
using WhaleDeck.Domain.Entities;
using WhaleDeck.Infrastructure.Persistence;

namespace WhaleDeck.IntegrationTests;

public sealed class NativeApplicationMetadataProjectionTests
{
    [NativePostgresFact]
    public async Task ApplicationMetadataSurvivesLegacyDiscoveryAndBothInstallationEventOrders()
    {
        var connection = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("WHALEDECK_NATIVE_TEST_CONNECTION"));
        if (connection.Database is null || !Regex.IsMatch(connection.Database, "^wdv_appmeta_[a-f0-9]{16}$"))
            throw new InvalidOperationException("Application metadata validation requires its isolated database namespace.");
        await using var db = new PlatformDbContext(new DbContextOptionsBuilder<PlatformDbContext>().UseNpgsql(connection.ConnectionString).Options);
        await db.Database.MigrateAsync();
        await db.ApplicationResources.ExecuteDeleteAsync();
        await db.ManagedResources.ExecuteDeleteAsync();
        await db.ApplicationInstallations.ExecuteDeleteAsync();
        var legacy = new ApplicationInstallation
        {
            CatalogAppId = "legacy-team", DisplayName = "原来的采购团队", TemplateId = "custom-template",
            TemplateVersion = "7", InstalledVersion = "fixed-image", InstalledBySubject = "original-owner"
        };
        db.ApplicationInstallations.Add(legacy); await db.SaveChangesAsync();
        await Sync(db, Resource("legacy-team", "legacy-team", new()));
        db.ChangeTracker.Clear();
        var stored = await db.ApplicationInstallations.SingleAsync(item => item.CatalogAppId == "legacy-team");
        Assert.Equal("原来的采购团队", stored.DisplayName);
        Assert.Equal("custom-template", stored.TemplateId);
        Assert.Equal("original-owner", stored.InstalledBySubject);

        await Sync(db, Resource("manifest-team", "新的采购团队", new()
        {
            ["displayName"] = "新的采购团队", ["templateId"] = "bundled-purchase-list-generator", ["templateVersion"] = "1"
        }));
        db.ChangeTracker.Clear();
        stored = await db.ApplicationInstallations.SingleAsync(item => item.CatalogAppId == "manifest-team");
        Assert.Equal("新的采购团队", stored.DisplayName);
        Assert.Equal("bundled-purchase-list-generator", stored.TemplateId);
        Assert.Equal("1", stored.TemplateVersion);
        await Sync(db, Resource("new-team", "new-team", new()));
        db.ChangeTracker.Clear();
        stored = await db.ApplicationInstallations.SingleAsync(item => item.CatalogAppId == "new-team");
        Assert.Equal("new-team", stored.DisplayName);
        Assert.Equal("managed-compose", stored.TemplateId);
        var discoveredId = stored.Id;
        await Project(db, Job("new-team", "确认后的采购团队"), "Succeeded");
        await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        stored = await db.ApplicationInstallations.SingleAsync(item => item.CatalogAppId == "new-team");
        Assert.Equal(discoveredId, stored.Id);
        Assert.Equal("确认后的采购团队", stored.DisplayName);
        Assert.Equal("bundled-purchase-list-generator", stored.TemplateId);
        Assert.Equal("1", stored.TemplateVersion);
        Assert.Equal("system:discovery", stored.InstalledBySubject);
        await Sync(db, Resource("new-team", "new-team", new()));
        db.ChangeTracker.Clear();
        Assert.Equal("确认后的采购团队", (await db.ApplicationInstallations.SingleAsync(item => item.Id == discoveredId)).DisplayName);

        await Project(db, Job("job-first", "先完成任务的采购团队"), "Succeeded");
        await db.SaveChangesAsync();
        await Sync(db, Resource("job-first", "job-first", new()));
        db.ChangeTracker.Clear();
        stored = await db.ApplicationInstallations.SingleAsync(item => item.CatalogAppId == "job-first");
        Assert.Equal("先完成任务的采购团队", stored.DisplayName);
        Assert.Equal("bundled-purchase-list-generator", stored.TemplateId);
        Assert.Equal("installing-user", stored.InstalledBySubject);
        await Project(db, Job("job-first", "失败任务不能改名"), "Failed");
        await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        Assert.Equal("先完成任务的采购团队", (await db.ApplicationInstallations.SingleAsync(item => item.Id == stored.Id)).DisplayName);
        Assert.Equal(4, await db.ApplicationInstallations.CountAsync());
    }

    private static ManagedResourceDto Resource(string slug, string name, Dictionary<string, string> attributes) =>
        new("application:" + slug, name, "ComposeApplication", "Running", "fixed-image", false, attributes);

    private static OperationJob Job(string slug, string name) => new()
    {
        JobType = "applications.install", ActorSubject = "installing-user", IdempotencyKey = Guid.NewGuid().ToString("N"),
        RequestJson = JsonSerializer.Serialize(new { parameters = new Dictionary<string, string>
        {
            ["slug"] = slug, ["displayName"] = name, ["templateId"] = "bundled-purchase-list-generator",
            ["templateVersion"] = "1", ["image"] = "fixed-image"
        } })
    };

    private static async Task Sync(PlatformDbContext db, ManagedResourceDto resource)
    {
        var gateway = DispatchProxy.Create<IAgentGateway, DiscoveryProxy>();
        ((DiscoveryProxy)gateway).Resource = resource;
        var method = typeof(WhaleDeck.Worker.Worker).GetMethod("SyncManagedResources", BindingFlags.NonPublic | BindingFlags.Static)!;
        await (Task)method.Invoke(null, [db, gateway, CancellationToken.None])!;
    }

    private static Task Project(PlatformDbContext db, OperationJob job, string state) =>
        (Task)typeof(WhaleDeck.Worker.Worker).GetMethod("ProjectApplicationOperation", BindingFlags.NonPublic | BindingFlags.Static)!
            .Invoke(null, [db, job, state, null, CancellationToken.None])!;

    public class DiscoveryProxy : DispatchProxy
    {
        public ManagedResourceDto Resource { get; set; } = null!;
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
            targetMethod?.Name == nameof(IAgentGateway.ListResourcesAsync)
                ? Task.FromResult<IReadOnlyCollection<ManagedResourceDto>>((string)args![0]! == "applications" ? [Resource] : [])
                : throw new InvalidOperationException("Metadata discovery cannot issue Agent mutations.");
    }
}
