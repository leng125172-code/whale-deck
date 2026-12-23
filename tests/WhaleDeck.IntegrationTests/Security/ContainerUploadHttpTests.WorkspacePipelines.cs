using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using WhaleDeck.Application.Abstractions;
using WhaleDeck.Application.Development;
using WhaleDeck.Application.Models;
using WhaleDeck.Domain.Entities;
using WhaleDeck.Infrastructure.Persistence;

namespace WhaleDeck.IntegrationTests.Security;

public sealed partial class ContainerUploadHttpTests
{
    internal static async Task RunWorkspacePipelinesInPostgres(DbContextOptions<PlatformDbContext> options, bool isolatedParallel = false)
    {
        var clock = new WorkspaceRunClock();
        var directory = new WorkspaceReportHttpFixture();
        var runner = new PipelineAgentFixture();
        await using var db = new PlatformDbContext(options);
        var workspaceId = Guid.NewGuid();
        var environment = DevelopmentWorkspaces.EncodeEnvironment(new(1,
            [new("dotnet", "10.0.402", "example.test/dotnet@sha256:" + new string('a', 64)),
             new("node", "22", "example.test/node@sha256:" + new string('b', 64))]));
        const string root = "qa-workspace-root";
        var now = clock.GetUtcNow();
        db.DevelopmentWorkspaces.Add(new DevelopmentWorkspaceRecord
        {
            Id = workspaceId, Slug = isolatedParallel ? "pipeline-parallel-qa" : "pipeline-qa", OwnerSubject = "developer-subject", StorageRootId = root,
            State = WorkspaceStorageAllocation.Allocated, Version = 3, CpuMillis = 300, MemoryMiB = 512, DiskMiB = 512,
            EnvironmentJson = environment,
            EnvironmentSha256 = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(environment))),
            RequestSha256 = new string('a', 64), RegistrationKey = Guid.NewGuid(), CreatedAtUtc = now,
            StoragePlanSha256 = new string('c', 64), StorageAllocationStartedAtUtc = now, StorageAllocatedAtUtc = now
        });
        await db.SaveChangesAsync();

        void Configure(IServiceCollection services)
        {
            services.AddSingleton<TimeProvider>(clock);
            services.AddSingleton(new WorkspaceRegistrationPolicy { StorageRootIds = [root], CreateGroupIds = [directory.Group] });
            services.AddSingleton<IPrivilegedIdentityDirectory>(directory);
            services.AddSingleton<IWorkspaceRunnerGateway>(runner);
            services.AddScoped(_ => new PlatformDbContext(options));
            services.AddScoped<IDevelopmentWorkspaceRegistry, DevelopmentWorkspaceRegistry>();
            services.AddScoped<IWorkspaceReportAccess, WorkspaceReportAccessRepository>();
            services.AddScoped<WorkspaceReportAuthorization>();
            services.AddScoped<DevelopmentWorkspaces>();
            services.AddScoped<WorkspaceRuns>();
            services.AddScoped<IWorkspaceRunStore, WorkspaceRunRepository>();
            services.AddScoped<WorkspaceRunDispatcher>();
            services.AddScoped<WorkspacePipelines>();
            services.AddScoped<IWorkspacePipelineStore, WorkspacePipelineRepository>();
        }

        await using var app = await Fixture.Start(Configure);
        using var developer = await app.Client("developer-subject", false, TimeSpan.FromHours(1));
        using var admin = await app.Client("admin-subject", true, TimeSpan.FromHours(1));
        var csrf = await Csrf(developer);
        var adminCsrf = await Csrf(admin);
        var path = $"/api/v1/development/workspaces/{workspaceId:D}/pipelines";
        var graph = new WorkspacePipelineInput([
            new("node-tests", "node", "test", ["build"]),
            new("build", "dotnet", "build", []),
        ]);

        if (isolatedParallel)
        {
            await RunParallelScenario();
            return;
        }

        using (var cyclic = await Post(developer, csrf, new WorkspacePipelineInput([
            new("a", "dotnet", "build", ["b"]), new("b", "node", "test", ["a"])
        ]), Guid.NewGuid()))
            Assert.Equal(HttpStatusCode.BadRequest, cyclic.StatusCode);
        using (var unknown = await Post(developer, csrf,
                   new WorkspacePipelineInput([new("a", "dotnet", "build", ["missing"])]), Guid.NewGuid()))
            Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);
        using (var foreign = await Post(admin, adminCsrf, graph, Guid.NewGuid()))
            Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
        using (var noCsrf = await Post(developer, null, graph, Guid.NewGuid()))
            Assert.Equal(HttpStatusCode.BadRequest, noCsrf.StatusCode);

        var key = Guid.NewGuid();
        var pair = await Task.WhenAll(Post(developer, csrf, graph, key), Post(developer, csrf, graph, key));
        using var firstResponse = pair[0];
        using var retryResponse = pair[1];
        var first = await Accepted(firstResponse);
        Assert.Equal(first.PipelineId, (await Accepted(retryResponse)).PipelineId);
        Assert.Equal(["build", "node-tests"], first.Steps.Select(step => step.Key));
        Assert.All(first.Steps, step => Assert.Null(step.RunId));
        using (var conflict = await Post(developer, csrf, new WorkspacePipelineInput([graph.Steps[1]]), key))
            Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        using (var occupied = await Post(developer, csrf, graph, Guid.NewGuid()))
            Assert.Equal(HttpStatusCode.Conflict, occupied.StatusCode);
        using (var other = await admin.GetAsync($"{path}/{first.PipelineId:D}"))
            Assert.Equal(HttpStatusCode.NotFound, other.StatusCode);
        await Assert.ThrowsAsync<InvalidOperationException>(() => new JobRepository(db)
            .RequestCancellationAsync(first.PipelineId, "admin-subject", CancellationToken.None));

        await Task.WhenAll(PipelineTick(app.Scope()), PipelineTick(app.Scope()));
        var dispatched = await Read(first.PipelineId);
        var buildId = Assert.IsType<Guid>(dispatched.Steps[0].RunId);
        Assert.Null(dispatched.Steps[1].RunId);
        await RunTick(app.Scope());
        Assert.Equal(1, runner.StartCounts[buildId]);
        clock.Advance(5);
        await PipelineTick(app.Scope());
        Assert.Null((await Read(first.PipelineId)).Steps[1].RunId);

        await using var original = app.Scope();
        var restartedServices = new ServiceCollection();
        Configure(restartedServices);
        restartedServices.AddSingleton(original.ServiceProvider.GetRequiredService<ILoginSessionRegistry>());
        await using var restarted = restartedServices.BuildServiceProvider();
        await RunTick(restarted.CreateAsyncScope());
        clock.Advance(5);
        await PipelineTick(restarted.CreateAsyncScope());
        var nodeId = Assert.IsType<Guid>((await Read(first.PipelineId)).Steps[1].RunId);
        Assert.NotEqual(buildId, nodeId);
        await RunStepToCompletion();
        await PipelineTick(restarted.CreateAsyncScope());
        var completed = await Read(first.PipelineId);
        Assert.Equal("Succeeded", completed.State);
        Assert.All(completed.Steps, step => Assert.Equal(0, step.ExitCode));
        Assert.Equal(1, runner.StartCounts[buildId]);
        Assert.Equal(1, runner.StartCounts[nodeId]);
        var list = await developer.GetFromJsonAsync<WorkspacePipelineView[]>(path);
        Assert.Equal(first.PipelineId, Assert.Single(list!).PipelineId);

        runner.FailNode = true;
        var failing = await New(new([
            new("node-error", "node", "test", []),
            new("blocked", "dotnet", "test", ["node-error"]),
            new("independent", "dotnet", "build", []),
        ]));
        await PipelineTick(restarted.CreateAsyncScope());
        await RunStepToCompletion();
        await PipelineTick(restarted.CreateAsyncScope());
        await RunStepToCompletion();
        await PipelineTick(restarted.CreateAsyncScope());
        var failed = await Read(failing.PipelineId);
        Assert.Equal("Failed", failed.State);
        Assert.Equal(1, failed.Steps[0].ExitCode);
        Assert.Equal("DependencyFailed", failed.Steps[1].SkipReason);
        Assert.Null(failed.Steps[1].RunId);
        Assert.Equal("Succeeded", failed.Steps[2].State);

        var canceled = await New(graph);
        await PipelineTick(restarted.CreateAsyncScope());
        var beforeCancel = await Read(canceled.PipelineId);
        var queuedChild = Assert.IsType<Guid>(beforeCancel.Steps[0].RunId);
        using (var response = await developer.SendAsync(Write(developer, HttpMethod.Post,
                   $"{path}/{canceled.PipelineId:D}/cancel", csrf, null)))
            Assert.Equal("Canceled", (await Accepted(response)).State);
        await RunTick(restarted.CreateAsyncScope());
        Assert.False(runner.StartCounts.ContainsKey(queuedChild));
        Assert.Equal("Canceled", (await Read(canceled.PipelineId)).Steps[1].SkipReason);

        var revoked = await New(graph);
        await PipelineTick(restarted.CreateAsyncScope());
        var activeId = Assert.IsType<Guid>((await Read(revoked.PipelineId)).Steps[0].RunId);
        await RunTick(restarted.CreateAsyncScope());
        directory.LiveMembership = false;
        clock.Advance(5);
        await PipelineTick(restarted.CreateAsyncScope());
        await RunTick(restarted.CreateAsyncScope());
        clock.Advance(5);
        await PipelineTick(restarted.CreateAsyncScope());
        using (var denied = await developer.GetAsync($"{path}/{revoked.PipelineId:D}"))
            Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        directory.LiveMembership = true;
        var revokedState = await Read(revoked.PipelineId);
        Assert.Equal("Canceled", revokedState.State);
        Assert.Equal("WorkspaceUnavailable", revokedState.Steps[1].SkipReason);
        Assert.Contains(activeId, runner.CanceledRuns);
        Assert.Null(revokedState.Steps[1].RunId);
        Assert.Equal(6, await db.WorkspacePipelineSteps.CountAsync(step => step.RunId != null));
        Console.WriteLine("INBOX_PHASE=workspace-pipeline-postgres-idempotency-dependencies-restart-cancel-and-revocation");

        // An older pipeline must stay addressable after it leaves the 16 most recent rows.
        for (var i = 0; i < 16; i++)
        {
            clock.Advance(1);
            var later = await New(graph);
            using var cancel = await developer.SendAsync(Write(developer, HttpMethod.Post,
                $"{path}/{later.PipelineId:D}/cancel", csrf, null));
            Assert.Equal("Canceled", (await Accepted(cancel)).State);
        }
        var recent = Assert.IsType<WorkspacePipelineView[]>(await developer.GetFromJsonAsync<WorkspacePipelineView[]>(path));
        Assert.Equal(16, recent.Length);
        Assert.DoesNotContain(recent, row => row.PipelineId == first.PipelineId);
        var historical = await Read(first.PipelineId);
        Assert.Equal(workspaceId, historical.WorkspaceId);
        Assert.Equal(first.PipelineId, historical.PipelineId);
        Assert.Equal("Succeeded", historical.State);
        Assert.Equal(completed.Steps.Select(step => step.RunId), historical.Steps.Select(step => step.RunId));
        var operations = new WhaleDeck.Application.Services.OperationService(new JobRepository(db));
        Assert.Equal(workspaceId, (await operations.FindAsync(first.PipelineId, "developer-subject", default))!.WorkspaceId);
        Assert.Null((await operations.FindAsync(first.PipelineId, "admin-subject", default))!.WorkspaceId);
        using (var foreignHistory = await admin.GetAsync($"{path}/{first.PipelineId:D}"))
            Assert.Equal(HttpStatusCode.NotFound, foreignHistory.StatusCode);
        Console.WriteLine("INBOX_PHASE=workspace-pipeline-historical-detail");

        async Task RunParallelScenario()
        {
            var parallelGraph = new WorkspacePipelineInput([
                new("node-tests", "node", "test", []),
                new("build", "dotnet", "build", []),
                new("after-build", "dotnet", "build", ["build"]),
                new("after-both", "dotnet", "build", ["build", "node-tests"])
            ], true);
            var key = Guid.NewGuid();
            using (var unavailable = await Post(developer, csrf, parallelGraph, key))
                Assert.Equal(HttpStatusCode.ServiceUnavailable, unavailable.StatusCode);
            runner.IsolatedParallel = true;
            using var queued = await Post(developer, csrf, parallelGraph, key);
            var pipeline = await Accepted(queued);
            Assert.True(pipeline.IsolatedParallel);
            using (var conflict = await Post(developer, csrf, parallelGraph with { IsolatedParallel = false }, key))
                Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);

            await Task.WhenAll(PipelineTick(app.Scope()), PipelineTick(app.Scope()));
            var running = await Read(pipeline.PipelineId);
            var node = Assert.IsType<Guid>(running.Steps[0].RunId);
            var build = Assert.IsType<Guid>(running.Steps[1].RunId);
            Assert.All(running.Steps.Skip(2), step => Assert.Null(step.RunId));
            var assignedSlots = await db.WorkspaceRunIntents.AsNoTracking()
                .Where(run => run.Id == node || run.Id == build).OrderBy(run => run.ParallelSlot)
                .Select(run => run.ParallelSlot).ToArrayAsync();
            Assert.Equal([1, 2], assignedSlots);
            var runsPath = $"/api/v1/development/workspaces/{workspaceId:D}/runs";
            using (var occupied = await developer.SendAsync(Write(developer, HttpMethod.Post, runsPath, csrf,
                       JsonContent.Create(new WorkspaceRunInput("dotnet", "build")), Guid.NewGuid().ToString("D"))))
                Assert.Equal(HttpStatusCode.Conflict, occupied.StatusCode);

            runner.PendingObservations.TryAdd(node, 0);
            await Task.WhenAll(RunTick(app.Scope()), RunTick(app.Scope()));
            Assert.Equal(1, runner.StartCounts[node]);
            Assert.Equal(1, runner.StartCounts[build]);
            clock.Advance(5);
            await PipelineTick(app.Scope());
            Assert.All((await Read(pipeline.PipelineId)).Steps.Skip(2), step =>
            {
                Assert.Equal("Waiting", step.State);
                Assert.Null(step.SkipReason);
            });

            await RunTick(app.Scope());
            await RunTick(app.Scope());
            clock.Advance(5);
            await PipelineTick(app.Scope());
            var advanced = await Read(pipeline.PipelineId);
            Assert.Equal("Running", advanced.Steps[0].State);
            Assert.Equal("Succeeded", advanced.Steps[1].State);
            var successor = Assert.IsType<Guid>(advanced.Steps[2].RunId);
            Assert.Null(advanced.Steps[3].RunId);
            Assert.Equal(2, await db.WorkspaceRunIntents.AsNoTracking().Where(run => run.Id == successor)
                .Select(run => run.ParallelSlot).SingleAsync());
            await RunTick(app.Scope());
            await RunTick(app.Scope());
            Assert.Equal(1, runner.StartCounts[successor]);

            using var stop = await developer.SendAsync(Write(developer, HttpMethod.Post,
                $"{path}/{pipeline.PipelineId:D}/cancel", csrf, null));
            Assert.True((await Accepted(stop)).CancellationRequested);
            await RunTick(app.Scope());
            await RunTick(app.Scope());
            clock.Advance(5);
            await PipelineTick(app.Scope());
            var canceled = await Read(pipeline.PipelineId);
            Assert.Equal("Canceled", canceled.State);
            Assert.Equal("Canceled", canceled.Steps[3].SkipReason);
            Assert.Contains(node, runner.CanceledRuns);
            Assert.Contains(successor, runner.CanceledRuns);
            Assert.False(await db.WorkspaceRunIntents.AnyAsync(run => run.WorkspaceId == workspaceId && run.FinishedAtUtc == null));
            Console.WriteLine("INBOX_PHASE=workspace-pipeline-real-postgres-parallel-two-slots-dependency-mutable-exclusion-cancel");
        }

        Task<HttpResponseMessage> Post(HttpClient client, string? token, WorkspacePipelineInput input, Guid idempotency) =>
            client.SendAsync(Write(client, HttpMethod.Post, path, token, JsonContent.Create(input), idempotency.ToString("D")));

        async Task<WorkspacePipelineView> New(WorkspacePipelineInput input)
        {
            using var response = await Post(developer, csrf, input, Guid.NewGuid());
            return await Accepted(response);
        }

        async Task<WorkspacePipelineView> Read(Guid id) =>
            Assert.IsType<WorkspacePipelineView>(await developer.GetFromJsonAsync<WorkspacePipelineView>($"{path}/{id:D}"));

        static async Task<WorkspacePipelineView> Accepted(HttpResponseMessage response)
        {
            Assert.True(response.StatusCode == HttpStatusCode.Accepted,
                $"{response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
            return Assert.IsType<WorkspacePipelineView>(await response.Content.ReadFromJsonAsync<WorkspacePipelineView>());
        }

        async Task RunStepToCompletion()
        {
            await RunTick(restarted.CreateAsyncScope());
            clock.Advance(5);
            await RunTick(restarted.CreateAsyncScope());
            clock.Advance(5);
        }

        static async Task PipelineTick(AsyncServiceScope scope)
        {
            await using var lifetime = scope;
            await scope.ServiceProvider.GetRequiredService<WorkspacePipelines>().TickAsync(CancellationToken.None);
        }

        static async Task RunTick(AsyncServiceScope scope)
        {
            await using var lifetime = scope;
            await scope.ServiceProvider.GetRequiredService<WorkspaceRunDispatcher>().TickAsync(CancellationToken.None);
        }
    }

    private sealed class PipelineAgentFixture : IWorkspaceRunnerGateway
    {
        public ConcurrentDictionary<Guid, int> StartCounts { get; } = [];
        public ConcurrentBag<Guid> CanceledRuns { get; } = [];
        public bool FailNode { get; set; }
        public bool IsolatedParallel { get; set; }
        public ConcurrentDictionary<Guid, byte> PendingObservations { get; } = [];

        public Task<WorkspaceRunnerFeatures> GetFeaturesAsync(WorkspaceRunInput input, CancellationToken token) =>
            Task.FromResult(new WorkspaceRunnerFeatures(IsolatedParallel, false, false, false, false, false,
                IsolatedParallel: IsolatedParallel));

        public Task<WorkspaceRunnerReceipt> StartAsync(TerminalActor actor, WorkspaceDefinition workspace, WorkspaceRunCommand command, CancellationToken token)
        {
            Assert.Equal(workspace.OwnerSubject, actor.Subject);
            if (command.Runtime == "dotnet") Assert.Equal(["/usr/share/dotnet/dotnet", "build"], command.Arguments);
            else Assert.Equal("/usr/local/bin/node", command.Arguments[0]);
            StartCounts.AddOrUpdate(command.RunId, 1, (_, count) => count + 1);
            throw new WorkspaceRunnerException(WorkspaceRunnerFailure.Retryable);
        }

        public Task<WorkspaceRunnerReceipt> ObserveAsync(TerminalActor actor, WorkspaceDefinition workspace, WorkspaceRunCommand command, CancellationToken token)
        {
            if (PendingObservations.ContainsKey(command.RunId))
                throw new WorkspaceRunnerException(WorkspaceRunnerFailure.Retryable);
            var failed = FailNode && command.Runtime == "node";
            return Task.FromResult(new WorkspaceRunnerReceipt(command.RunId, new string('d', 64),
                failed ? "Failed" : "Succeeded", failed ? 1 : 0));
        }

        public Task<WorkspaceRunnerReceipt> CancelAsync(TerminalActor actor, WorkspaceDefinition workspace, WorkspaceRunCommand command, CancellationToken token)
        {
            CanceledRuns.Add(command.RunId);
            return Task.FromResult(new WorkspaceRunnerReceipt(command.RunId, new string('d', 64), "Cancelled", null));
        }

        public Task<WorkspaceRunnerReceipt> ReclaimAsync(TerminalActor actor, WorkspaceDefinition workspace, WorkspaceRunCommand command, CancellationToken token) =>
            throw new InvalidOperationException("Pipeline fixture expected the original run receipt");
    }
}
