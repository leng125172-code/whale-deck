using System.Net;
using System.Net.Http.Json;
using Grpc.Core;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using WhaleDeck.Application.Abstractions;
using WhaleDeck.Application.Development;
using WhaleDeck.Application.Models;
using WhaleDeck.Infrastructure.Persistence;

namespace WhaleDeck.IntegrationTests.Security;

public sealed partial class ContainerUploadHttpTests
{
    internal static async Task RegisterDevelopmentWorkspacesInPostgres(DbContextOptions<PlatformDbContext> options)
    {
        var directory = new WorkspaceReportHttpFixture();
        var storage = new WorkspaceStorageFaultFixture(options);
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["DevelopmentWorkspaces:StorageRootIds:0"] = "qa-workspace-root",
            ["DevelopmentWorkspaces:CreateGroupIds:0"] = directory.Group.ToString("D"),
            ["DevelopmentWorkspaces:Capacity:CpuMillis"] = "2000",
            ["DevelopmentWorkspaces:Capacity:MemoryMiB"] = "2048",
            ["DevelopmentWorkspaces:Capacity:DiskMiB"] = "4096",
            ["DevelopmentWorkspaces:Runtimes:dotnet:Version"] = "10.0.402",
            ["DevelopmentWorkspaces:Runtimes:dotnet:Image"] = "mcr.microsoft.com/dotnet/sdk@sha256:0d99ebf1ccad15037b5c98c9fe8979d6b8dbac23812feae2277a0b277b5c5ffa",
            ["DevelopmentWorkspaces:Runtimes:node:Version"] = "24.15.0",
            ["DevelopmentWorkspaces:Runtimes:node:Image"] = "docker.io/library/node@sha256:152aceace5c03e2597988763165ee33e3fd3633636db0fc983cd2e126b02cfde",
            ["DevelopmentWorkspaces:Runtimes:python:Version"] = "3.13.18-pytest9.2.0",
            ["DevelopmentWorkspaces:Runtimes:python:Image"] = "whaledeck/python-test@sha256:a10794623a496700504fa58c137b88217d3a79cf35c944628657ae1a224bc1ed"
        }).Build();
        var policy = configuration.GetSection("DevelopmentWorkspaces").Get<WorkspaceRegistrationPolicy>()!;
        DevelopmentWorkspaces.ValidatePolicy(policy);
        Task<Fixture> StartFixture() => Fixture.Start(services =>
        {
            services.AddSingleton(TimeProvider.System);
            services.AddSingleton(policy);
            services.AddSingleton<IPrivilegedIdentityDirectory>(directory);
            services.AddScoped(_ => new PlatformDbContext(options));
            services.AddScoped<IWorkspaceReportAccess, WorkspaceReportAccessRepository>();
            services.AddScoped<WorkspaceReportAuthorization>();
            services.AddScoped<WorkspaceReportGrantManagement>();
            services.AddScoped<IDevelopmentWorkspaceRegistry, DevelopmentWorkspaceRegistry>();
            services.AddScoped<DevelopmentWorkspaces>();
            services.AddScoped<WorkspaceStorageAllocation>();
            services.AddSingleton<IWorkspaceStorageGateway>(storage);
        });
        await using var fixture = await StartFixture();
        using var admin = await fixture.Client("admin-subject", true);
        using var developer = await fixture.Client("developer-subject", false);
        using var stranger = await fixture.Client("ordinary-subject", false);
        const string path = "/api/v1/development/workspaces";
        var adminToken = await Csrf(admin);
        var developerToken = await Csrf(developer);
        var strangerToken = await Csrf(stranger);
        var manifest = await developer.GetFromJsonAsync<WorkspaceCatalog>(path + "/catalog");
        Assert.Equal(3, manifest!.Runtimes.Length);
        var command = new WorkspaceRegistrationCommand("alpha", "qa-workspace-root", ["node", "python", "dotnet"], new(1000, 1024, 2048));
        using (var denied = await Register(stranger, strangerToken, command, Guid.NewGuid()))
            Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        using (var unsafeRoot = await Register(admin, adminToken, command with { StorageRootId = "unapproved" }, Guid.NewGuid()))
            Assert.Equal(HttpStatusCode.BadRequest, unsafeRoot.StatusCode);
        using (var unpinned = await Register(admin, adminToken, command with { Runtimes = ["node-latest"] }, Guid.NewGuid()))
            Assert.Equal(HttpStatusCode.BadRequest, unpinned.StatusCode);
        using (var csrf = await Register(admin, null, command, Guid.NewGuid()))
            Assert.Equal(HttpStatusCode.BadRequest, csrf.StatusCode);

        var key = Guid.NewGuid();
        var concurrent = await Task.WhenAll(Register(admin, adminToken, command, key), Register(admin, adminToken, command, key));
        using var first = concurrent[0];
        using var second = concurrent[1];
        Assert.Contains(concurrent, response => response.StatusCode == HttpStatusCode.Created);
        Assert.Contains(concurrent, response => response.StatusCode == HttpStatusCode.OK);
        var original = (await first.Content.ReadFromJsonAsync<WorkspaceRegistrationReceipt>())!;
        var duplicate = (await second.Content.ReadFromJsonAsync<WorkspaceRegistrationReceipt>())!;
        Assert.Equal(original.Workspace.Id, duplicate.Workspace.Id);
        Assert.Equal(original.Workspace.CreatedAtUtc, duplicate.Workspace.CreatedAtUtc);
        Assert.Equal(original.Workspace.EnvironmentSha256, duplicate.Workspace.EnvironmentSha256);
        Assert.Equal("Registered", original.Workspace.State);
        Assert.Collection(original.Workspace.Environment.Runtimes,
            runtime => Assert.Equal("dotnet", runtime.Key), runtime => Assert.Equal("node", runtime.Key),
            runtime => Assert.Equal("python", runtime.Key));
        using (var keyConflict = await Register(admin, adminToken, command with { Slug = "different" }, key))
            Assert.Equal(HttpStatusCode.Conflict, keyConflict.StatusCode);
        using (var slugConflict = await Register(developer, developerToken, command, Guid.NewGuid()))
            Assert.Equal(HttpStatusCode.Conflict, slugConflict.StatusCode);

        var contenders = await Task.WhenAll(
            Register(developer, developerToken, command with { Slug = "beta" }, Guid.NewGuid()),
            Register(developer, developerToken, command with { Slug = "gamma" }, Guid.NewGuid()));
        using var created = Assert.Single(contenders, response => response.StatusCode == HttpStatusCode.Created);
        using var limited = Assert.Single(contenders, response => response.StatusCode == HttpStatusCode.Conflict);
        var owned = (await created.Content.ReadFromJsonAsync<WorkspaceRegistrationReceipt>())!.Workspace;
        Assert.Equal("developer-subject", owned.OwnerSubject);
        using (var capacity = await Register(admin, adminToken, command with { Slug = "over-capacity" }, Guid.NewGuid()))
            Assert.Equal(HttpStatusCode.Conflict, capacity.StatusCode);

        var page = (await admin.GetFromJsonAsync<WorkspacePage>(path + "?take=1"))!;
        Assert.Equal("alpha", Assert.Single(page.Items).Slug);
        Assert.Equal("alpha", page.NextAfter);
        var next = (await admin.GetFromJsonAsync<WorkspacePage>(path + "?take=1&after=alpha"))!;
        Assert.Equal(owned.Slug, Assert.Single(next.Items).Slug);
        Assert.Null(next.NextAfter);
        var mine = (await developer.GetFromJsonAsync<WorkspacePage>(path))!;
        Assert.Equal(owned.Id, Assert.Single(mine.Items).Id);
        using (var foreign = await developer.GetAsync($"{path}/{original.Workspace.Id:D}"))
            Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);

        var grantPath = $"{path}/{owned.Id:D}/report-access/{directory.Group:D}";
        using var put = Write(admin, HttpMethod.Put, grantPath, adminToken, JsonContent.Create(new { enabled = true, expectedVersion = 0 }));
        using var grant = await admin.SendAsync(put);
        Assert.Equal(HttpStatusCode.OK, grant.StatusCode);

        var storagePlanPath = $"{path}/{owned.Id:D}/storage-plan";
        var applyPath = $"{path}/{owned.Id:D}/storage-allocation";
        var preflightPath = $"{path}/{owned.Id:D}/runner-preflight";
        using (var premature = await Preflight(developer, developerToken))
            Assert.Equal(HttpStatusCode.Conflict, premature.StatusCode);
        var plan = (await developer.GetFromJsonAsync<WorkspaceStoragePlan>(storagePlanPath))!;
        Assert.Equal(owned.Id, plan.WorkspaceId);
        Assert.Equal(owned.EnvironmentSha256, plan.EnvironmentSha256);
        Assert.Equal(owned.StorageRootId, plan.StorageRootId);
        Assert.Equal(owned.Budget.DiskMiB, plan.DiskMiB);
        using (var foreignPlan = await admin.GetAsync(storagePlanPath))
            Assert.Equal(HttpStatusCode.NotFound, foreignPlan.StatusCode);
        using (var foreignApply = await Allocate(admin, adminToken, new WorkspaceStorageApplyCommand(plan.PlanSha256)))
            Assert.Equal(HttpStatusCode.NotFound, foreignApply.StatusCode);
        using (var tamper = await Allocate(developer, developerToken, new WorkspaceStorageApplyCommand(new string('0', 64))))
            Assert.Equal(HttpStatusCode.Conflict, tamper.StatusCode);
        using (var pathInjection = await Allocate(developer, developerToken, new { plan.PlanSha256, hostPath = "/data" }))
            Assert.Equal(HttpStatusCode.BadRequest, pathInjection.StatusCode);
        using (var csrf = await Allocate(developer, null, new WorkspaceStorageApplyCommand(plan.PlanSha256)))
            Assert.Equal(HttpStatusCode.BadRequest, csrf.StatusCode);
        directory.LiveMembership = false;
        using (var revoked = await Allocate(developer, developerToken, new WorkspaceStorageApplyCommand(plan.PlanSha256)))
            Assert.Equal(HttpStatusCode.Forbidden, revoked.StatusCode);
        directory.LiveMembership = true;
        Assert.Equal(0, storage.Calls);

        var apply = new WorkspaceStorageApplyCommand(plan.PlanSha256);
        using (var lostReply = await Allocate(developer, developerToken, apply))
            Assert.Equal(HttpStatusCode.ServiceUnavailable, lostReply.StatusCode);
        var allocating = (await developer.GetFromJsonAsync<WorkspaceDefinition>($"{path}/{owned.Id:D}"))!;
        Assert.Equal(WorkspaceStorageAllocation.Allocating, allocating.State);
        Assert.Equal(2, allocating.Version);
        Assert.Equal(1, storage.Calls);
        using (var uncertain = await Preflight(developer, developerToken))
            Assert.Equal(HttpStatusCode.Conflict, uncertain.StatusCode);
        directory.LiveMembership = false;
        using (var revokedRetry = await Allocate(developer, developerToken, apply))
            Assert.Equal(HttpStatusCode.Forbidden, revokedRetry.StatusCode);
        Assert.Equal(1, storage.Calls);
        directory.LiveMembership = true;

        await using var recovery = await StartFixture();
        using var recoveredDeveloper = await recovery.Client("developer-subject", false);
        var recoveredToken = await Csrf(recoveredDeveloper);
        var retries = await Task.WhenAll(Allocate(recoveredDeveloper, recoveredToken, apply),
            Allocate(recoveredDeveloper, recoveredToken, apply));
        foreach (var response in retries)
        {
            using (response)
            {
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                var allocated = (await response.Content.ReadFromJsonAsync<WorkspaceDefinition>())!;
                Assert.Equal(WorkspaceStorageAllocation.Allocated, allocated.State);
                Assert.Equal(3, allocated.Version);
                Assert.Equal(owned.EnvironmentSha256, allocated.EnvironmentSha256);
                Assert.Equal(owned.Budget, allocated.Budget);
            }
        }
        var calls = storage.Calls;
        Assert.InRange(calls, 2, 3);
        using (var replay = await Allocate(developer, developerToken, apply))
            Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        Assert.Equal(calls, storage.Calls);
        Assert.Equal(plan, await developer.GetFromJsonAsync<WorkspaceStoragePlan>(storagePlanPath));
        using (var foreignPreflight = await Preflight(admin, adminToken))
            Assert.Equal(HttpStatusCode.NotFound, foreignPreflight.StatusCode);
        using (var csrf = await Preflight(developer, null))
            Assert.Equal(HttpStatusCode.BadRequest, csrf.StatusCode);
        directory.LiveMembership = false;
        using (var revokedPreflight = await Preflight(developer, developerToken))
            Assert.Equal(HttpStatusCode.Forbidden, revokedPreflight.StatusCode);
        directory.LiveMembership = true;
        Assert.Equal(0, storage.Attestations);
        storage.QuotaDrift = true;
        using (var drifted = await Preflight(developer, developerToken))
            Assert.Equal(HttpStatusCode.Conflict, drifted.StatusCode);
        storage.QuotaDrift = false;
        using (var response = await Preflight(developer, developerToken))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var ready = (await response.Content.ReadFromJsonAsync<WorkspaceRunnerPreflight>())!;
            Assert.Equal(owned.Id, ready.WorkspaceId);
            Assert.Equal(3, ready.WorkspaceVersion);
            Assert.Equal(owned.EnvironmentSha256, ready.EnvironmentSha256);
            Assert.Equal(owned.Environment.Runtimes, ready.Environment.Runtimes);
            Assert.Equal(owned.Budget, ready.Budget);
        }
        Assert.Equal(2, storage.Attestations);
        Assert.Equal(calls, storage.Calls);
        await using var verification = new PlatformDbContext(options);
        var stored = await verification.DevelopmentWorkspaces.AsNoTracking().SingleAsync(row => row.Id == owned.Id);
        Assert.Equal(plan.PlanSha256, stored.StoragePlanSha256);
        Assert.NotNull(stored.StorageAllocatedAtUtc);
        Assert.True(stored.CreatedAtUtc <= stored.StorageAllocationStartedAtUtc);
        Assert.True(stored.StorageAllocationStartedAtUtc <= stored.StorageAllocatedAtUtc);
        var audit = await verification.AuditEvents.AsNoTracking()
            .Where(row => row.TargetId == owned.Id.ToString("D") && row.Action.StartsWith("development.workspace.storage."))
            .OrderBy(row => row.Action).ToArrayAsync();
        Assert.Equal(["development.workspace.storage.begin", "development.workspace.storage.complete"], audit.Select(row => row.Action));
        Assert.All(audit, row => Assert.Equal("developer-subject", row.ActorSubject));
        Console.WriteLine("INBOX_PHASE=development-workspace-allocation-real-http-postgres-lost-reply-concurrency");
        Console.WriteLine("INBOX_PHASE=development-workspace-runner-preflight-real-http-postgres-owner-pins-quota-drift");

        async Task<HttpResponseMessage> Register(HttpClient client, string? token, WorkspaceRegistrationCommand body, Guid requestKey)
        {
            using var request = Write(client, HttpMethod.Post, path, token, JsonContent.Create(body), requestKey.ToString("D"));
            return await client.SendAsync(request);
        }

        async Task<HttpResponseMessage> Allocate(HttpClient client, string? token, object body)
        {
            using var request = Write(client, HttpMethod.Post, applyPath, token, JsonContent.Create(body));
            return await client.SendAsync(request);
        }

        async Task<HttpResponseMessage> Preflight(HttpClient client, string? token)
        {
            using var request = Write(client, HttpMethod.Post, preflightPath, token);
            return await client.SendAsync(request);
        }
    }

    internal static async Task RegisterWorkspaceTemplatesInPostgres(DbContextOptions<PlatformDbContext> options)
    {
        const string path = "/api/v1/development/workspaces";
        var directory = new WorkspaceReportHttpFixture();
        Task<Fixture> Start(string nodeVersion, char imageDigit, char postgresDigestDigit = 'd')
        {
            var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["DevelopmentWorkspaces:StorageRootIds:0"] = "qa-workspace-root",
                ["DevelopmentWorkspaces:CreateGroupIds:0"] = directory.Group.ToString("D"),
                ["DevelopmentWorkspaces:Capacity:CpuMillis"] = "200000",
                ["DevelopmentWorkspaces:Capacity:MemoryMiB"] = "200000",
                ["DevelopmentWorkspaces:Capacity:DiskMiB"] = "200000",
                ["DevelopmentWorkspaces:Runtimes:dotnet:Version"] = "10.0.402",
                ["DevelopmentWorkspaces:Runtimes:dotnet:Image"] = "mcr.microsoft.com/dotnet/sdk@sha256:" + new string('a', 64),
                ["DevelopmentWorkspaces:Runtimes:node:Version"] = nodeVersion,
                ["DevelopmentWorkspaces:Runtimes:node:Image"] = "docker.io/library/node@sha256:" + new string(imageDigit, 64),
                ["DevelopmentWorkspaces:Postgres:Version"] = "18.6",
                ["DevelopmentWorkspaces:Postgres:Image"] = "docker.io/library/postgres@sha256:" + new string(postgresDigestDigit, 64),
                ["DevelopmentWorkspaces:Templates:qa-combination:WithPostgres"] = "true",
                ["DevelopmentWorkspaces:Templates:qa-combination:Runtimes:0"] = "node",
                ["DevelopmentWorkspaces:Templates:qa-combination:Runtimes:1"] = "dotnet",
                ["DevelopmentWorkspaces:Templates:qa-combination:Budget:CpuMillis"] = "700",
                ["DevelopmentWorkspaces:Templates:qa-combination:Budget:MemoryMiB"] = "768",
                ["DevelopmentWorkspaces:Templates:qa-combination:Budget:DiskMiB"] = "1024"
            }).Build();
            var policy = config.GetSection("DevelopmentWorkspaces").Get<WorkspaceRegistrationPolicy>()!;
            DevelopmentWorkspaces.ValidatePolicy(policy);
            return Fixture.Start(services =>
            {
                services.AddSingleton(TimeProvider.System);
                services.AddSingleton(policy);
                services.AddSingleton<IPrivilegedIdentityDirectory>(directory);
                services.AddScoped(_ => new PlatformDbContext(options));
                services.AddScoped<IWorkspaceReportAccess, WorkspaceReportAccessRepository>();
                services.AddScoped<WorkspaceReportAuthorization>();
                services.AddScoped<IDevelopmentWorkspaceRegistry, DevelopmentWorkspaceRegistry>();
                services.AddScoped<DevelopmentWorkspaces>();
            });
        }

        await using var fixture = await Start("24.15.0", 'b');
        using var developer = await fixture.Client("developer-subject", false);
        using var ordinary = await fixture.Client("ordinary-subject", false);
        using (var denied = await ordinary.GetAsync(path + "/catalog"))
            Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        var token = await Csrf(developer);
        var catalog = (await developer.GetFromJsonAsync<WorkspaceCatalog>(path + "/catalog"))!;
        Assert.Null(Assert.Single(catalog.Templates, template => template.Key == "dotnet-vue").Services);
        Assert.DoesNotContain(catalog.Templates, template => template.Key == "python");
        var template = Assert.Single(catalog.Templates, value => value.Key == "qa-combination");
        Assert.Equal(new(700, 768, 1024), template.Budget);
        var postgres = Assert.Single(template.Services!);
        Assert.Equal(new WorkspaceRuntimeSpec("postgres", "18.6", "docker.io/library/postgres@sha256:" + new string('d', 64)),
            postgres);
        Assert.Collection(template.Runtimes, runtime => Assert.Equal("dotnet", runtime.Key), runtime => Assert.Equal("node", runtime.Key));
        var command = new WorkspaceRegistrationCommand("template-first", "qa-workspace-root", ["node", "dotnet"], template.Budget)
        {
            Template = new(template.Key, template.ManifestSha256)
        };
        var key = Guid.NewGuid();
        using (var mismatch = await Register(developer, token, command with { Budget = new(900, 768, 1024) }, key))
        {
            Assert.Equal(HttpStatusCode.Conflict, mismatch.StatusCode);
            await Code(mismatch, "WORKSPACE_TEMPLATE_CHANGED");
        }
        using (var mismatchedRuntimes = await Register(developer, token, command with { Runtimes = ["node"] }, key))
            Assert.Equal(HttpStatusCode.Conflict, mismatchedRuntimes.StatusCode);
        using (var csrf = await Register(developer, null, command, key))
            Assert.Equal(HttpStatusCode.BadRequest, csrf.StatusCode);
        var requests = await Task.WhenAll(Register(developer, token, command, key), Register(developer, token, command, key));
        using var created = Assert.Single(requests, response => response.StatusCode == HttpStatusCode.Created);
        using var replay = Assert.Single(requests, response => response.StatusCode == HttpStatusCode.OK);
        var original = (await created.Content.ReadFromJsonAsync<WorkspaceRegistrationReceipt>())!.Workspace;
        Assert.Equal(command.Template, original.Template);
        Assert.Equal(2, original.Environment.Version);
        Assert.Equal(postgres, Assert.Single(original.Environment.Services!));
        Assert.Equal(original.Id, (await replay.Content.ReadFromJsonAsync<WorkspaceRegistrationReceipt>())!.Workspace.Id);
        using (var matching = await Register(developer, token, command with { Slug = "template-copy" }, Guid.NewGuid()))
        {
            Assert.Equal(HttpStatusCode.Created, matching.StatusCode);
            var copy = (await matching.Content.ReadFromJsonAsync<WorkspaceRegistrationReceipt>())!.Workspace;
            Assert.NotEqual(original.Id, copy.Id);
            Assert.Equal(original.Template, copy.Template);
            Assert.Equal(original.Budget, copy.Budget);
            Assert.Equal(original.EnvironmentSha256, copy.EnvironmentSha256);
        }

        await using var next = await Start("24.16.0", 'c');
        using var restarted = await next.Client("developer-subject", false);
        var restartedToken = await Csrf(restarted);
        var current = (await restarted.GetFromJsonAsync<WorkspaceCatalog>(path + "/catalog"))!;
        var newTemplate = Assert.Single(current.Templates, value => value.Key == template.Key);
        Assert.NotEqual(template.ManifestSha256, newTemplate.ManifestSha256);
        var persisted = (await restarted.GetFromJsonAsync<WorkspaceDefinition>($"{path}/{original.Id:D}"))!;
        Assert.Equal(original.Template, persisted.Template);
        Assert.Equal(original.Environment.Runtimes, persisted.Environment.Runtimes);
        Assert.Equal(postgres, Assert.Single(persisted.Environment.Services!));
        Assert.Equal(original.EnvironmentSha256, persisted.EnvironmentSha256);
        using (var savedReply = await Register(restarted, restartedToken, command, key))
        {
            Assert.Equal(HttpStatusCode.OK, savedReply.StatusCode);
            Assert.Equal(original.Id, (await savedReply.Content.ReadFromJsonAsync<WorkspaceRegistrationReceipt>())!.Workspace.Id);
        }
        using (var stale = await Register(restarted, restartedToken, command with { Slug = "template-stale" }, Guid.NewGuid()))
        {
            Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
            await Code(stale, "WORKSPACE_TEMPLATE_CHANGED");
        }
        var refreshed = command with { Slug = "template-current", Template = new(newTemplate.Key, newTemplate.ManifestSha256) };
        using (var approved = await Register(restarted, restartedToken, refreshed, Guid.NewGuid()))
        {
            Assert.Equal(HttpStatusCode.Created, approved.StatusCode);
            var currentWorkspace = (await approved.Content.ReadFromJsonAsync<WorkspaceRegistrationReceipt>())!.Workspace;
            Assert.Equal(refreshed.Template, currentWorkspace.Template);
            Assert.Equal(newTemplate.Runtimes, currentWorkspace.Environment.Runtimes);
        }
        await using var changedService = await Start("24.16.0", 'c', 'e');
        using var withUpdatedService = await changedService.Client("developer-subject", false);
        var updatedServiceCatalog = (await withUpdatedService.GetFromJsonAsync<WorkspaceCatalog>(path + "/catalog"))!;
        var sameTools = Assert.Single(updatedServiceCatalog.Templates, value => value.Key == template.Key);
        Assert.Equal(newTemplate.Runtimes, sameTools.Runtimes);
        Assert.NotEqual(newTemplate.ManifestSha256, sameTools.ManifestSha256);
        Assert.EndsWith(new string('e', 64), Assert.Single(sameTools.Services!).Image);
        var saved = (await withUpdatedService.GetFromJsonAsync<WorkspaceDefinition>($"{path}/{original.Id:D}"))!;
        Assert.Equal(postgres, Assert.Single(saved.Environment.Services!));
        await using var db = new PlatformDbContext(options);
        Assert.Single(await db.DevelopmentWorkspaces.Where(row => row.Id == original.Id && row.TemplateSha256 == template.ManifestSha256).ToArrayAsync());
        Assert.Equal(1, await db.AuditEvents.CountAsync(row => row.TargetId == original.Id.ToString("D") && row.Action == "development.workspace.register"));
        Assert.False(await db.DevelopmentWorkspaces.AnyAsync(row => row.Slug == "template-stale"));
        Console.WriteLine("INBOX_PHASE=development-workspace-templates-real-http-postgres-catalog-drift-replay");
        Console.WriteLine("INBOX_PHASE=development-workspace-postgres-service-pin-real-http-postgres-drift");

        static async Task Code(HttpResponseMessage response, string expected)
        {
            var problem = await response.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>();
            Assert.Equal(expected, problem.GetProperty("code").GetString());
        }

        static async Task<HttpResponseMessage> Register(HttpClient client, string? csrf, WorkspaceRegistrationCommand input, Guid id)
        {
            using var request = Write(client, HttpMethod.Post, path, csrf, JsonContent.Create(input), id.ToString("D"));
            return await client.SendAsync(request);
        }
    }

    private sealed class WorkspaceStorageFaultFixture(DbContextOptions<PlatformDbContext> options) : IWorkspaceStorageGateway
    {
        private int _calls;
        private WorkspaceStoragePlan? _published;
        public int Calls => Volatile.Read(ref _calls);
        public int Attestations { get; private set; }
        public bool QuotaDrift { get; set; }

        public Task AttestAsync(TerminalActor actor, WorkspaceDefinition workspace, CancellationToken token)
        {
            Attestations++;
            Assert.Equal(WorkspaceStorageAllocation.Allocated, workspace.State);
            Assert.Equal(actor.Subject, workspace.OwnerSubject);
            Assert.Equal(_published, WorkspaceStorageAllocation.BuildPlan(workspace));
            if (QuotaDrift) throw new RpcException(new Status(StatusCode.FailedPrecondition, "WORKSPACE_STORAGE_QUOTA_BINDING_CHANGED"));
            return Task.CompletedTask;
        }

        public async Task AllocateAsync(TerminalActor actor, WorkspaceDefinition workspace, CancellationToken token)
        {
            await using var observer = new PlatformDbContext(options);
            var row = await observer.DevelopmentWorkspaces.AsNoTracking().SingleAsync(record => record.Id == workspace.Id, token);
            var plan = WorkspaceStorageAllocation.BuildPlan(workspace);
            Assert.Equal(WorkspaceStorageAllocation.Allocating, workspace.State);
            Assert.Contains(row.State, new[] { WorkspaceStorageAllocation.Allocating, WorkspaceStorageAllocation.Allocated });
            Assert.Equal(plan.PlanSha256, row.StoragePlanSha256);
            Assert.Equal(actor.Subject, row.OwnerSubject);
            Interlocked.Increment(ref _calls);
            var previous = Interlocked.CompareExchange(ref _published, plan, null);
            if (previous is null)
                throw new RpcException(new Status(StatusCode.Unavailable, "fixture lost reply after publish"));
            Assert.Equal(previous, plan);
        }
    }
}
