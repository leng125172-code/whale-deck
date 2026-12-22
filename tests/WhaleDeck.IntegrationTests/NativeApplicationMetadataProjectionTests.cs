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

    [NativePostgresFact]
    public async Task LastReadTimeoutLeavesThePreviousDiscoveryIntact()
    {
        var connection = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("WHALEDECK_NATIVE_TEST_CONNECTION"));
        if (connection.Database is null || !Regex.IsMatch(connection.Database, "^wdv_appmeta_[a-f0-9]{16}$"))
            throw new InvalidOperationException("Application metadata validation requires its isolated database namespace.");
        await using var db = new PlatformDbContext(new DbContextOptionsBuilder<PlatformDbContext>().UseNpgsql(connection.ConnectionString).Options);
        await db.Database.MigrateAsync();
        var slug = "timeout-" + Guid.NewGuid().ToString("N");
        await Sync(db, Resource(slug, "原始名称", new() { ["displayName"] = "原始名称" }));
        db.ChangeTracker.Clear();
        var gateway = DispatchProxy.Create<IAgentGateway, DiscoveryProxy>();
        var proxy = (DiscoveryProxy)gateway;
        proxy.Resource = Resource(slug, "更新名称", new() { ["displayName"] = "更新名称" });
        proxy.StallLastRead = true;
        var cycle = new WhaleDeck.Worker.WorkerCycle { AgentReadLimit = TimeSpan.FromMilliseconds(100) };
        var timeout = await Assert.ThrowsAsync<TimeoutException>(() =>
            WhaleDeck.Worker.Worker.SyncManagedResources(db, gateway, cycle, CancellationToken.None)
                .WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal("Agent read timed out.", timeout.Message);
        Assert.Equal("ReadSystemdUnits", cycle.Stage);
        Assert.False(db.ChangeTracker.HasChanges());
        Assert.Equal("原始名称", (await db.ApplicationInstallations.AsNoTracking().SingleAsync(x => x.CatalogAppId == slug)).DisplayName);
        proxy.StallLastRead = false;
        await WhaleDeck.Worker.Worker.SyncManagedResources(db, gateway, cycle, CancellationToken.None);
        Assert.Equal("更新名称", (await db.ApplicationInstallations.AsNoTracking().SingleAsync(x => x.CatalogAppId == slug)).DisplayName);
    }

    private static async Task Sync(PlatformDbContext db, ManagedResourceDto resource)
    {
        var gateway = DispatchProxy.Create<IAgentGateway, DiscoveryProxy>();
        ((DiscoveryProxy)gateway).Resource = resource;
        await WhaleDeck.Worker.Worker.SyncManagedResources(db, gateway, new WhaleDeck.Worker.WorkerCycle(), CancellationToken.None);
    }

    private static Task Project(PlatformDbContext db, OperationJob job, string state) =>
        (Task)typeof(WhaleDeck.Worker.Worker).GetMethod("ProjectApplicationOperation", BindingFlags.NonPublic | BindingFlags.Static)!
            .Invoke(null, [db, job, state, null, CancellationToken.None])!;

    public class DiscoveryProxy : DispatchProxy
    {
        public ManagedResourceDto Resource { get; set; } = null!;
        public bool StallLastRead { get; set; }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod?.Name != nameof(IAgentGateway.ListResourcesAsync))
                throw new InvalidOperationException("Metadata discovery cannot issue Agent mutations.");
            var kind = (string)args![0]!;
            if (StallLastRead && kind == "systemd") return WaitUntilCanceled((CancellationToken)args[1]!);
            return Task.FromResult<IReadOnlyCollection<ManagedResourceDto>>(kind == "applications" ? [Resource] : []);
        }

        private static async Task<IReadOnlyCollection<ManagedResourceDto>> WaitUntilCanceled(CancellationToken token)
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return [];
        }
    }
}
