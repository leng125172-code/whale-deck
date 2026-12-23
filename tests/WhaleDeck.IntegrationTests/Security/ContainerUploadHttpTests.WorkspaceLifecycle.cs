using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Configuration;
using Npgsql;
using WhaleDeck.Application.Abstractions;
using WhaleDeck.Application.Development;
using WhaleDeck.Application.Models;
using WhaleDeck.Domain.Entities;
using WhaleDeck.Infrastructure.Persistence;

namespace WhaleDeck.IntegrationTests.Security;

public sealed partial class ContainerUploadHttpTests
{
    private static readonly JsonSerializerOptions LifecycleJson = new(JsonSerializerDefaults.Web);
    internal static Task IdleWorkspaceLifecycleInPostgres(DbContextOptions<PlatformDbContext> options) =>
        ExerciseWorkspaceLifecycleInPostgres(options, verifyIdeDrain: false);

    internal static Task WorkspaceLifecycleIdeDrainInPostgres(DbContextOptions<PlatformDbContext> options) =>
        ExerciseWorkspaceLifecycleInPostgres(options, verifyIdeDrain: true);

    private static async Task ExerciseWorkspaceLifecycleInPostgres(DbContextOptions<PlatformDbContext> options,
        bool verifyIdeDrain)
    {
        var directory = new LifecycleDirectory();
        using var key = new LifecycleKey();
        var clock = new WorkspaceRunClock();
        var host = new LifecycleHost();
        var source = new LifecycleSource();
        var reports = new WorkspaceRunAgentFixture();
        await using var inspection = new PlatformDbContext(options);
        var original = await inspection.DevelopmentWorkspaces.AsNoTracking().FirstAsync(row => row.State == WorkspaceStorageAllocation.Allocated);
        var policy = new WorkspaceRegistrationPolicy
        {
            StorageRootIds = [original.StorageRootId], CreateGroupIds = [directory.Group],
            Runtimes = new(StringComparer.Ordinal) { ["node"] = new("22", "registry.example/node@sha256:" + new string('a', 64)) },
            GitRepositories = new(StringComparer.Ordinal) { ["lifecycle-repo"] = new(["developer-subject"]) }
        };
        if (verifyIdeDrain)
            policy.Runtimes.Add("code-server", new("4.146.0", "registry.example/code-server@sha256:" + new string('b', 64)));
        await using var server = await Fixture.Start(services =>
        {
            services.AddSingleton<TimeProvider>(clock);
            services.AddSingleton(policy);
            services.AddSingleton<IPrivilegedIdentityDirectory>(directory);
            services.AddScoped(_ => new PlatformDbContext(options));
            services.AddScoped<IDevelopmentWorkspaceRegistry, DevelopmentWorkspaceRegistry>();
            services.AddScoped<IWorkspaceReportAccess, WorkspaceReportAccessRepository>();
            services.AddScoped<WorkspaceReportAuthorization>();
            services.AddScoped<DevelopmentWorkspaces>();
            services.AddScoped<WorkspaceStorageAllocation>();
            services.AddSingleton<IWorkspaceStorageGateway>(new LifecycleStorage());
            services.AddScoped<WorkspaceRuns>();
            services.AddScoped<IWorkspaceRunStore, WorkspaceRunRepository>();
            services.AddScoped<WorkspaceRunDispatcher>();
            services.AddScoped<IWorkspaceSessionStore, WorkspaceSessionRepository>();
            services.AddScoped<WorkspaceSessions>();
            services.AddSingleton<IWorkspaceRunnerGateway>(reports);
            services.AddScoped<IWorkspaceRunReportWork, WorkspaceRunRepository>();
            services.AddScoped<IWorkspaceCollectedReportStore, WorkspaceRunReportRepository>();
            services.AddSingleton<IWorkspaceTestArtifactGateway>(reports);
            services.AddScoped<WorkspaceRunReportPipeline>();
            services.AddScoped<WorkspaceSources>();
            services.AddScoped<IWorkspaceSourceStore, WorkspaceSourceRepository>();
            services.AddSingleton(_ => new WorkspaceSourceProtector(key.Configuration));
            services.AddSingleton<IWorkspaceSourceGateway>(source);
            services.AddScoped<WorkspaceSourceDispatcher>();
            services.AddScoped<IWorkspaceLifecycleStore, WorkspaceLifecycleRepository>();
            services.AddScoped<WorkspaceLifecycle>();
            services.AddScoped<WorkspaceLifecycleDispatcher>();
            services.AddSingleton<IWorkspaceLifecycleGateway>(host);
        });
        using var owner = await server.Client("developer-subject", false, TimeSpan.FromHours(1));
        using var admin = await server.Client("admin-subject", true, TimeSpan.FromHours(1));
        using var recovery = await server.Client("recovery-admin", true, TimeSpan.FromHours(1));
        using var outsider = await server.Client("outsider", false, TimeSpan.FromHours(1));
        var ownerCsrf = await Csrf(owner); var adminCsrf = await Csrf(admin); var recoveryCsrf = await Csrf(recovery);
        using var registration = await Send(owner, HttpMethod.Post, "/api/v1/development/workspaces", ownerCsrf,
            new WorkspaceRegistrationCommand("lifecycle-" + Guid.NewGuid().ToString("N")[..16], original.StorageRootId,
                verifyIdeDrain ? ["code-server", "node"] : ["node"], new(100, 128, 256)), Guid.NewGuid());
        Assert.Equal(HttpStatusCode.Created, registration.StatusCode);
        var registered = (await registration.Content.ReadFromJsonAsync<WorkspaceRegistrationReceipt>())!.Workspace;
        var path = $"/api/v1/development/workspaces/{registered.Id:D}";
        var allocation = (await owner.GetFromJsonAsync<WorkspaceStoragePlan>(path + "/storage-plan"))!;
        using (var response = await Send(owner, HttpMethod.Post, path + "/storage-allocation", ownerCsrf,
                   new WorkspaceStorageApplyCommand(allocation.PlanSha256)))
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var baseline = (await owner.GetFromJsonAsync<WorkspaceDefinition>(path))!;
        Assert.Equal("Active", baseline.LifecycleState);

        if (verifyIdeDrain)
        {
            await VerifyIdeDrain();
            await VerifySharedBudgetAdmission();
            return;
        }

        var historyPath = path + "/lifecycle/history";
        Assert.Empty((await owner.GetFromJsonAsync<WorkspaceLifecycleHistory>(historyPath))!.Items);
        using (var denied = await outsider.GetAsync(historyPath))
            Assert.Equal(HttpStatusCode.NotFound, denied.StatusCode);
        foreach (var query in new[] { "?take=0", "?take=51", "?before=invalid", $"?before={Guid.Empty:D}" })
            Assert.Equal(HttpStatusCode.BadRequest, (await owner.GetAsync(historyPath + query)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await owner.GetAsync(historyPath + $"?before={Guid.NewGuid():D}")).StatusCode);
        var runKey = Guid.NewGuid();
        var input = new WorkspaceRunInput("node", "test");
        using var queued = await Send(owner, HttpMethod.Post, path + "/runs", ownerCsrf, input, runKey);
        var run = (await queued.Content.ReadFromJsonAsync<WorkspaceRunView>())!;
        using (var busy = await admin.GetAsync(path + "/lifecycle/plan?action=stop"))
            Assert.Equal(HttpStatusCode.Conflict, busy.StatusCode);
        using (var cancel = await Send(owner, HttpMethod.Post, path + $"/runs/{run.RunId:D}/cancel", ownerCsrf))
            Assert.Equal(HttpStatusCode.Accepted, cancel.StatusCode);
        await Tick<WorkspaceRunReportPipeline>(pipeline => pipeline.TickAsync(CancellationToken.None));

        var importId = Guid.NewGuid();
        var archive = new WorkspaceSourceInput("tar", 10, new string('a', 64));
        var sourcePath = path + $"/source-imports/{importId:D}";
        using (var begin = await Send(owner, HttpMethod.Put, sourcePath, ownerCsrf, archive))
            Assert.True(begin.IsSuccessStatusCode);
        using (var busy = await admin.GetAsync(path + "/lifecycle/plan?action=stop"))
            Assert.Equal(HttpStatusCode.Conflict, busy.StatusCode);
        using (var cancel = await Send(owner, HttpMethod.Post, sourcePath + "/cancel", ownerCsrf))
            Assert.Equal(HttpStatusCode.Accepted, cancel.StatusCode);
        await Tick<WorkspaceSourceDispatcher>(dispatcher => dispatcher.TickAsync(CancellationToken.None));
        Assert.Equal(1, source.Aborts);

        var gitId = Guid.NewGuid();
        var gitPath = path + $"/source-imports/{gitId:D}";
        using (var begin = await Send(owner, HttpMethod.Put, gitPath + "/git", ownerCsrf, new WorkspaceGitInput("lifecycle-repo", "HEAD")))
            Assert.Equal(HttpStatusCode.Accepted, begin.StatusCode);
        using (var cancel = await Send(owner, HttpMethod.Post, gitPath + "/cancel", ownerCsrf))
            Assert.Equal(HttpStatusCode.Accepted, cancel.StatusCode);
        using (var draining = await admin.GetAsync(path + "/lifecycle/plan?action=stop"))
        {
            Assert.Equal(HttpStatusCode.Conflict, draining.StatusCode);
            Assert.Equal("WORKSPACE_LIFECYCLE_GIT_DRAINING", (await draining.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
        }
        clock.Advance(181);

        using (var denied = await outsider.GetAsync(path + "/lifecycle/plan?action=stop"))
            Assert.Equal(HttpStatusCode.NotFound, denied.StatusCode);
        var stop = (await admin.GetFromJsonAsync<WorkspaceLifecyclePlan>(path + "/lifecycle/plan?action=stop"))!;
        using (var denied = await Send(admin, HttpMethod.Post, path + "/lifecycle", null, new WorkspaceLifecycleCommand("stop", stop.PlanSha256), Guid.NewGuid()))
            Assert.Equal(HttpStatusCode.BadRequest, denied.StatusCode);
        // Keep the later 10s clock reversal outside the Git cancellation drain window.
        clock.Advance(20);
        var stopKey = Guid.NewGuid();
        using var admitted = await Send(admin, HttpMethod.Post, path + "/lifecycle", adminCsrf,
            new WorkspaceLifecycleCommand("stop", stop.PlanSha256), stopKey);
        Assert.Equal(HttpStatusCode.Accepted, admitted.StatusCode);
        var intent = (await admitted.Content.ReadFromJsonAsync<WorkspaceLifecycleView>())!;
        Assert.Equal("Stopping", (await owner.GetFromJsonAsync<WorkspaceDefinition>(path))!.LifecycleState);
        using (var duplicate = await Send(admin, HttpMethod.Post, path + "/lifecycle", adminCsrf,
                   new WorkspaceLifecycleCommand("stop", stop.PlanSha256), stopKey))
            Assert.Equal(intent.OperationId, (await duplicate.Content.ReadFromJsonAsync<WorkspaceLifecycleView>())!.OperationId);
        using (var newRun = await Send(owner, HttpMethod.Post, path + "/runs", ownerCsrf, input, Guid.NewGuid()))
            Assert.Equal(HttpStatusCode.Conflict, newRun.StatusCode);
        using (var newSource = await Send(owner, HttpMethod.Put, path + $"/source-imports/{Guid.NewGuid():D}", ownerCsrf, archive))
            Assert.Equal(HttpStatusCode.Conflict, newSource.StatusCode);
        await Assert.ThrowsAsync<InvalidOperationException>(() => new JobRepository(inspection)
            .RequestCancellationAsync(intent.OperationId, "admin-subject", CancellationToken.None));

        host.LoseReply = true;
        await Tick<WorkspaceLifecycleDispatcher>(dispatcher => dispatcher.TickAsync(CancellationToken.None));
        Assert.Equal(1, host.Effects);
        Assert.Equal("Stopping", (await owner.GetFromJsonAsync<WorkspaceDefinition>(path))!.LifecycleState);
        clock.Advance(6);
        host.AfterApply = () => directory.FirstAdministrator = false;
        await Tick<WorkspaceLifecycleDispatcher>(dispatcher => dispatcher.TickAsync(CancellationToken.None));
        var unauthorized = (await recovery.GetFromJsonAsync<WorkspaceLifecycleView>(path + $"/lifecycle/{intent.OperationId:D}"))!;
        Assert.Equal("WORKSPACE_LIFECYCLE_AUTHORIZATION_REQUIRED", unauthorized.Code);
        Assert.Null(unauthorized.CompletedAtUtc);
        host.AfterApply = null;
        using (var authorized = await Send(recovery, HttpMethod.Post, path + $"/lifecycle/{intent.OperationId:D}/authorize", recoveryCsrf))
            Assert.Equal(HttpStatusCode.Accepted, authorized.StatusCode);
        await Tick<WorkspaceLifecycleDispatcher>(dispatcher => dispatcher.TickAsync(CancellationToken.None));
        var stopped = (await owner.GetFromJsonAsync<WorkspaceDefinition>(path))!;
        Assert.Equal("Stopped", stopped.LifecycleState);
        Assert.Equal(2, stopped.LifecycleVersion);
        Assert.Equal(1, host.Effects);
        Assert.Equal("recovery-admin", host.LastOperator);
        Assert.Equal("developer-subject", host.LastOwner);
        using (var replay = await Send(owner, HttpMethod.Post, path + "/runs", ownerCsrf, input, runKey))
            Assert.Equal(run.RunId, (await replay.Content.ReadFromJsonAsync<WorkspaceRunView>())!.RunId);
        using (var replay = await Send(owner, HttpMethod.Put, sourcePath, ownerCsrf, archive))
            Assert.True(replay.IsSuccessStatusCode);
        using (var preflight = await Send(owner, HttpMethod.Post, path + "/runner-preflight", ownerCsrf))
            Assert.Equal(HttpStatusCode.Conflict, preflight.StatusCode);

        // Database admission protects persisted stops even from an older producer
        // that has no lifecycle-aware application check.
        var oldRun = await inspection.WorkspaceRunIntents.AsNoTracking().SingleAsync(row => row.Id == run.RunId);
        var rawId = Guid.NewGuid();
        var blocked = await Assert.ThrowsAsync<PostgresException>(() => inspection.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO development_workspace_runs(id, workspace_id, runtime, task, login_binding, snapshot_json, available_at_utc)
            VALUES ({rawId}, {registered.Id}, 'node', 'test', {oldRun.LoginBinding}, CAST({oldRun.SnapshotJson} AS jsonb), {clock.GetUtcNow()})
            """));
        Assert.Equal(PostgresErrorCodes.CheckViolation, blocked.SqlState);
        Assert.Equal("ck_workspace_lifecycle_admission", blocked.ConstraintName);

        inspection.WorkspaceSourceIntents.Add(new()
        {
            Id = Guid.NewGuid(), WorkspaceId = registered.Id, OwnerSubject = "developer-subject", LoginBinding = oldRun.LoginBinding,
            WorkspaceJson = JsonSerializer.Serialize(baseline, LifecycleJson),
            Format = "tar", ArchiveBytes = 10, ArchiveSha256 = new string('a', 64), State = WorkspaceSources.Uploading,
            AvailableAtUtc = clock.GetUtcNow(), ExpiresAtUtc = clock.GetUtcNow().AddHours(1)
        });
        var blockedSource = await Assert.ThrowsAsync<DbUpdateException>(() => inspection.SaveChangesAsync());
        Assert.Equal("ck_workspace_lifecycle_admission", Assert.IsType<PostgresException>(blockedSource.InnerException).ConstraintName);
        inspection.ChangeTracker.Clear();

        directory.OwnerDeleted = true;
        clock.Advance(-10);
        var resume = (await recovery.GetFromJsonAsync<WorkspaceLifecyclePlan>(path + "/lifecycle/plan?action=resume"))!;
        using (var response = await Send(recovery, HttpMethod.Post, path + "/lifecycle", recoveryCsrf,
                   new WorkspaceLifecycleCommand("resume", resume.PlanSha256), Guid.NewGuid()))
            Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        await Tick<WorkspaceLifecycleDispatcher>(dispatcher => dispatcher.TickAsync(CancellationToken.None));
        var active = (await recovery.GetFromJsonAsync<WorkspaceDefinition>(path))!;
        Assert.Equal("Active", active.LifecycleState);
        Assert.Equal(3, active.LifecycleVersion);
        clock.Advance(10);
        var latest = (await recovery.GetFromJsonAsync<WorkspaceLifecycleView>(path + "/lifecycle"))!;
        Assert.Equal("resume", latest.Action);
        var firstPage = (await recovery.GetFromJsonAsync<WorkspaceLifecycleHistory>(historyPath + "?take=1"))!;
        Assert.Equal(registered.Id, firstPage.WorkspaceId);
        var newest = Assert.Single(firstPage.Items);
        Assert.Equal(latest.OperationId, newest.OperationId);
        Assert.Equal(newest.OperationId, firstPage.NextBefore);
        var older = (await recovery.GetFromJsonAsync<WorkspaceLifecycleHistory>(historyPath + $"?before={newest.OperationId:D}&take=1"))!;
        var prior = Assert.Single(older.Items);
        Assert.Null(older.NextBefore);
        Assert.Equal(intent.OperationId, prior.OperationId);
        Assert.Equal("stop", prior.Action);
        Assert.True(prior.CreatedAtUtc > newest.CreatedAtUtc);
        Assert.Equal("Succeeded", newest.State);
        Assert.NotNull(newest.CompletedAtUtc);
        Console.WriteLine("INBOX_PHASE=workspace-lifecycle-history-clock-reversal");
        Assert.Equal(baseline.OwnerSubject, active.OwnerSubject);
        Assert.Equal(baseline.EnvironmentSha256, active.EnvironmentSha256);
        Assert.Equal(baseline.Budget, active.Budget);
        await using (var scope = server.Scope())
        {
            var queue = scope.ServiceProvider.GetRequiredService<IWorkspaceRunStore>();
            await Assert.ThrowsAsync<InvalidOperationException>(() => queue.EnqueueAsync(baseline,
                new("developer-subject", null, [], oldRun.LoginBinding, "stale", null), Guid.NewGuid(), input, CancellationToken.None));
        }
        // A producer already inside its shared fence must commit before stop's
        // exclusive admission proceeds; the new pending run then invalidates stop.
        directory.OwnerDeleted = false;
        var lateId = Guid.NewGuid();
        await using (var producer = new PlatformDbContext(options))
        await using (var transaction = await producer.Database.BeginTransactionAsync())
        {
            await producer.Database.ExecuteSqlInterpolatedAsync($"SELECT id FROM development_workspaces WHERE id = {registered.Id} FOR SHARE");
            var nextPlan = (await recovery.GetFromJsonAsync<WorkspaceLifecyclePlan>(path + "/lifecycle/plan?action=stop"))!;
            var waitingStop = Send(recovery, HttpMethod.Post, path + "/lifecycle", recoveryCsrf,
                new WorkspaceLifecycleCommand("stop", nextPlan.PlanSha256), Guid.NewGuid());
            var observed = false;
            for (var attempt = 0; attempt < 100; attempt++)
            {
                var locks = await inspection.Database.SqlQueryRaw<int>("""
                    SELECT count(*)::integer AS "Value" FROM pg_stat_activity
                    WHERE datname = current_database() AND pid <> pg_backend_pid() AND wait_event_type = 'Lock'
                        AND query LIKE '%development_workspaces%FOR UPDATE%'
                    """).SingleAsync();
                if (locks > 0) { observed = true; break; }
                await Task.Delay(20);
            }
            Assert.True(observed, "Stop did not wait for the workspace producer fence");
            producer.OperationJobs.Add(new OperationJob
            {
                Id = lateId, JobType = WorkspaceRuns.JobType, ActorSubject = baseline.OwnerSubject,
                ResourceId = registered.Id, IdempotencyKey = lateId.ToString("D"), CreatedAtUtc = clock.GetUtcNow()
            });
            producer.WorkspaceRunIntents.Add(new WorkspaceRunIntent
            {
                Id = lateId, WorkspaceId = registered.Id, Runtime = "node", Task = "test", LoginBinding = oldRun.LoginBinding,
                SnapshotJson = JsonSerializer.Serialize(new { Workspace = active,
                    Command = WorkspaceRuns.BindCommand(lateId, active, input, 14) }, LifecycleJson),
                AvailableAtUtc = clock.GetUtcNow()
            });
            await producer.SaveChangesAsync();
            await transaction.CommitAsync();
            using var rejectedStop = await waitingStop.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(HttpStatusCode.Conflict, rejectedStop.StatusCode);
        }
        using (var canceledLate = await Send(owner, HttpMethod.Post, path + $"/runs/{lateId:D}/cancel", ownerCsrf))
            Assert.Equal(HttpStatusCode.Accepted, canceledLate.StatusCode);
        await Tick<WorkspaceRunReportPipeline>(pipeline => pipeline.TickAsync(CancellationToken.None));
        Assert.Equal(2, host.Effects);
        Assert.Equal(2, await inspection.WorkspaceLifecycleIntents.CountAsync(row => row.WorkspaceId == registered.Id && row.FinishedAtUtc != null));
        Assert.True(await inspection.AuditEvents.AnyAsync(row => row.JobId == intent.OperationId &&
            row.Action == "development.workspace.lifecycle.reauthorize" && row.ActorSubject == "recovery-admin"));
        Assert.Equal("admin-subject", (await inspection.OperationJobs.AsNoTracking().SingleAsync(row => row.Id == intent.OperationId)).ActorSubject);
        Console.WriteLine("INBOX_PHASE=workspace-idle-lifecycle-real-http-postgres-fence-replay-lost-reply-admin-recovery");

        async Task VerifyIdeDrain()
        {
            var ideInput = new WorkspaceRunInput("code-server", "ide");
            var firstIde = await QueueIde();
            var firstPlan = (await recovery.GetFromJsonAsync<WorkspaceLifecyclePlan>(path + "/lifecycle/plan?action=stop"))!;
            Assert.Equal(firstIde.RunId, firstPlan.IdeRunId);
            using (var cancel = await Send(owner, HttpMethod.Post, path + $"/runs/{firstIde.RunId:D}/cancel", ownerCsrf))
                Assert.Equal(HttpStatusCode.Accepted, cancel.StatusCode);
            var nextIde = await QueueIde();
            using (var stale = await Send(recovery, HttpMethod.Post, path + "/lifecycle", recoveryCsrf,
                       new WorkspaceLifecycleCommand("stop", firstPlan.PlanSha256), Guid.NewGuid()))
                Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);

            WorkspaceSessionLease lease;
            var target = new WorkspaceSessionTarget(registered.Id, "ide", "code-server", nextIde.RunId, nextIde.RunId,
                "https://ide-lifecycle.example.test");
            await using (var scope = server.Scope())
            {
                var queue = scope.ServiceProvider.GetRequiredService<IWorkspaceRunStore>();
                var ideClaim = (await queue.ClaimAsync(CancellationToken.None))!;
                Assert.Equal(nextIde.RunId, ideClaim.Run.RunId);
                Assert.Null(ideClaim.Command.ReportRetentionDays);
                Assert.True(await queue.EnterDispatchAsync(ideClaim, CancellationToken.None));
                await queue.DeferAsync(ideClaim, CancellationToken.None);
                var sessions = scope.ServiceProvider.GetRequiredService<WorkspaceSessions>();
                var admission = await sessions.IssueAsync(ideClaim.Actor, target, CancellationToken.None);
                lease = await sessions.ClaimAsync(ideClaim.Actor, target, target.Origin, admission.SessionId, admission.Ticket,
                    CancellationToken.None);
            }

            var ideStop = (await recovery.GetFromJsonAsync<WorkspaceLifecyclePlan>(path + "/lifecycle/plan?action=stop"))!;
            Assert.Equal(nextIde.RunId, ideStop.IdeRunId);
            Assert.NotEqual(firstPlan.PlanSha256, ideStop.PlanSha256);
            var ideStopKey = Guid.NewGuid();
            using var stopping = await Send(recovery, HttpMethod.Post, path + "/lifecycle", recoveryCsrf,
                new WorkspaceLifecycleCommand("stop", ideStop.PlanSha256), ideStopKey);
            Assert.Equal(HttpStatusCode.Accepted, stopping.StatusCode);
            var stoppingOp = (await stopping.Content.ReadFromJsonAsync<WorkspaceLifecycleView>())!;
            using (var replay = await Send(recovery, HttpMethod.Post, path + "/lifecycle", recoveryCsrf,
                       new WorkspaceLifecycleCommand("stop", ideStop.PlanSha256), ideStopKey))
                Assert.Equal(stoppingOp.OperationId, (await replay.Content.ReadFromJsonAsync<WorkspaceLifecycleView>())!.OperationId);
            Assert.Equal("Stopping", (await owner.GetFromJsonAsync<WorkspaceDefinition>(path))!.LifecycleState);
            var revoked = await inspection.WorkspaceSessions.AsNoTracking().SingleAsync(row => row.Id == lease.SessionId);
            Assert.Equal(WorkspaceSessions.Revoked, revoked.CloseCode);
            Assert.Null(revoked.LeaseUntilUtc);
            Assert.True((await owner.GetFromJsonAsync<WorkspaceRunView>(path + $"/runs/{nextIde.RunId:D}"))!.CancellationRequested);

            await Tick<WorkspaceLifecycleDispatcher>(dispatcher => dispatcher.TickAsync(CancellationToken.None));
            Assert.Equal(0, host.Effects);
            var waiting = (await recovery.GetFromJsonAsync<WorkspaceLifecycleView>(path + $"/lifecycle/{stoppingOp.OperationId:D}"))!;
            Assert.Equal(WorkspaceLifecycle.IdeDraining, waiting.Code);
            Assert.Equal("WaitingForIde", waiting.Phase);
            Assert.Null(waiting.CompletedAtUtc);
            reports.LoseCancelReply = true;
            await Tick<WorkspaceRunDispatcher>(dispatcher => dispatcher.TickAsync(CancellationToken.None));
            clock.Advance(6);
            await Tick<WorkspaceLifecycleDispatcher>(dispatcher => dispatcher.TickAsync(CancellationToken.None));
            Assert.Equal(0, host.Effects);
            Assert.Equal("Stopping", (await owner.GetFromJsonAsync<WorkspaceDefinition>(path))!.LifecycleState);
            Assert.Equal(1, await inspection.OperationJobEvents.CountAsync(row => row.JobId == stoppingOp.OperationId &&
                row.MessageCode == WorkspaceLifecycle.IdeDraining));
            await Tick<WorkspaceRunDispatcher>(dispatcher => dispatcher.TickAsync(CancellationToken.None));
            Assert.Equal(2, reports.Cancels);
            var closed = (await owner.GetFromJsonAsync<WorkspaceRunView>(path + $"/runs/{nextIde.RunId:D}"))!;
            Assert.Equal("Cancelled", closed.HostStatus);
            Assert.Null(closed.ReportStatus);
            clock.Advance(6);
            await Tick<WorkspaceLifecycleDispatcher>(dispatcher => dispatcher.TickAsync(CancellationToken.None));
            Assert.Equal(1, host.Effects);
            Assert.Equal("Stopped", (await owner.GetFromJsonAsync<WorkspaceDefinition>(path))!.LifecycleState);

            var reopen = (await recovery.GetFromJsonAsync<WorkspaceLifecyclePlan>(path + "/lifecycle/plan?action=resume"))!;
            using (var reopened = await Send(recovery, HttpMethod.Post, path + "/lifecycle", recoveryCsrf,
                       new WorkspaceLifecycleCommand("resume", reopen.PlanSha256), Guid.NewGuid()))
                Assert.Equal(HttpStatusCode.Accepted, reopened.StatusCode);
            await Tick<WorkspaceLifecycleDispatcher>(dispatcher => dispatcher.TickAsync(CancellationToken.None));
            var queuedIde = await QueueIde();
            var pendingPlan = (await recovery.GetFromJsonAsync<WorkspaceLifecyclePlan>(path + "/lifecycle/plan?action=stop"))!;
            Assert.Equal(queuedIde.RunId, pendingPlan.IdeRunId);
            using (var stoppedBeforeDispatch = await Send(recovery, HttpMethod.Post, path + "/lifecycle", recoveryCsrf,
                       new WorkspaceLifecycleCommand("stop", pendingPlan.PlanSha256), Guid.NewGuid()))
                Assert.Equal(HttpStatusCode.Accepted, stoppedBeforeDispatch.StatusCode);
            var neverStarted = (await owner.GetFromJsonAsync<WorkspaceRunView>(path + $"/runs/{queuedIde.RunId:D}"))!;
            Assert.Equal("CanceledBeforeDispatch", neverStarted.Phase);
            Assert.True(neverStarted.CancellationRequested);
            Assert.Null(neverStarted.HostStatus);
            await Tick<WorkspaceLifecycleDispatcher>(dispatcher => dispatcher.TickAsync(CancellationToken.None));
            Assert.Equal("Stopped", (await owner.GetFromJsonAsync<WorkspaceDefinition>(path))!.LifecycleState);
            Assert.Equal(2, reports.Cancels);
            Assert.Equal(3, host.Effects);
            Console.WriteLine("INBOX_PHASE=workspace-lifecycle-ide-drain-exact-plan-atomic-revoke-and-host-receipt");

            async Task<WorkspaceRunView> QueueIde()
            {
                using var response = await Send(owner, HttpMethod.Post, path + "/runs", ownerCsrf, ideInput, Guid.NewGuid());
                Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
                return (await response.Content.ReadFromJsonAsync<WorkspaceRunView>())!;
            }
        }

        async Task VerifySharedBudgetAdmission()
        {
            var resume = (await recovery.GetFromJsonAsync<WorkspaceLifecyclePlan>(path + "/lifecycle/plan?action=resume"))!;
            using (var resumed = await Send(recovery, HttpMethod.Post, path + "/lifecycle", recoveryCsrf,
                       new WorkspaceLifecycleCommand("resume", resume.PlanSha256), Guid.NewGuid()))
                Assert.Equal(HttpStatusCode.Accepted, resumed.StatusCode);
            await Tick<WorkspaceLifecycleDispatcher>(dispatcher => dispatcher.TickAsync(CancellationToken.None));

            var ide = new WorkspaceRunInput("code-server", "ide");
            var test = new WorkspaceRunInput("node", "test");
            var exclusiveKey = Guid.NewGuid();
            var exclusive = await Queue(ide, exclusiveKey);
            Assert.False(await inspection.WorkspaceRunIntents.Where(row => row.Id == exclusive.RunId)
                .Select(row => row.UseSharedBudget).SingleAsync());
            reports.SharedBudgetEnabled = true;
            using (var busy = await Submit(test, Guid.NewGuid()))
                Assert.Equal(HttpStatusCode.Conflict, busy.StatusCode);
            Assert.Equal(exclusive.RunId, (await Queue(ide, exclusiveKey)).RunId);
            Assert.Equal("CanceledBeforeDispatch", (await Cancel(exclusive.RunId)).Phase);

            var requests = await Task.WhenAll(Submit(ide, Guid.NewGuid()), Submit(test, Guid.NewGuid()),
                Submit(ide, Guid.NewGuid()), Submit(test, Guid.NewGuid()));
            WorkspaceRunView[] accepted;
            try
            {
                Assert.Equal(2, requests.Count(result => result.StatusCode == HttpStatusCode.Conflict));
                accepted = await Task.WhenAll(requests.Where(result => result.StatusCode == HttpStatusCode.Accepted)
                    .Select(async result => Assert.IsType<WorkspaceRunView>(await result.Content.ReadFromJsonAsync<WorkspaceRunView>())));
            }
            finally
            {
                foreach (var response in requests) response.Dispose();
            }
            var activeIde = Assert.Single(accepted, item => item.Task == "ide");
            var activeTest = Assert.Single(accepted, item => item.Task == "test");
            var activeIds = new[] { activeIde.RunId, activeTest.RunId };
            Assert.Equal(2, await inspection.WorkspaceRunIntents.CountAsync(row =>
                activeIds.Contains(row.Id) && row.UseSharedBudget && row.FinishedAtUtc == null));
            var migrator = inspection.GetService<IMigrator>();
            var refusedDowngrade = await Assert.ThrowsAsync<PostgresException>(
                () => migrator.MigrateAsync("20261207093038_DevelopmentWorkspaceSessions"));
            Assert.Equal("workspace_parallel_runs_active", refusedDowngrade.MessageText);
            await inspection.Database.MigrateAsync();

            await Task.WhenAll(Tick<WorkspaceRunDispatcher>(dispatcher => dispatcher.TickAsync(CancellationToken.None)),
                Tick<WorkspaceRunDispatcher>(dispatcher => dispatcher.TickAsync(CancellationToken.None)));
            Assert.Equal(2, reports.Starts);
            Assert.Equal("Running", (await Read(activeIde.RunId)).State);
            Assert.Equal("Running", (await Read(activeTest.RunId)).State);
            using (var stop = await recovery.GetAsync(path + "/lifecycle/plan?action=stop"))
                Assert.Equal(HttpStatusCode.Conflict, stop.StatusCode);

            var ideIntent = await inspection.WorkspaceRunIntents.AsNoTracking().SingleAsync(row => row.Id == activeIde.RunId);
            var desktopActor = new TerminalActor(baseline.OwnerSubject, null, [], ideIntent.LoginBinding, "desktop-test", null);
            var target = new WorkspaceSessionTarget(registered.Id, "ide", WorkspaceSessions.DesktopTargetName,
                Guid.NewGuid(), activeIde.RunId, "https://ide-lifecycle.example.test");
            await using var desktopScope = server.Scope();
            var desktopSessions = desktopScope.ServiceProvider.GetRequiredService<WorkspaceSessions>();
            var desktopRuns = desktopScope.ServiceProvider.GetRequiredService<WorkspaceRuns>();
            var issued = await desktopSessions.IssueAsync(desktopActor, target, CancellationToken.None);
            var paired = await desktopSessions.ClaimAsync(desktopActor, target, target.Origin, issued.SessionId,
                issued.Ticket, CancellationToken.None);
            var desktop = new WorkspaceDesktopTestSession(target, paired.SessionId, paired.ExpiresAtUtc);
            await Assert.ThrowsAsync<KeyNotFoundException>(() => desktopRuns.CancelDesktopTestAsync(
                desktopActor, desktop, activeIde.RunId, CancellationToken.None));
            Assert.True((await desktopRuns.CancelDesktopTestAsync(
                desktopActor, desktop, activeTest.RunId, CancellationToken.None)).CancellationRequested);
            await Tick<WorkspaceRunDispatcher>(dispatcher => dispatcher.TickAsync(CancellationToken.None));
            Assert.Equal("Cancelled", (await Read(activeTest.RunId)).HostStatus);
            Assert.False((await Read(activeIde.RunId)).CancellationRequested);

            var checkingCapability = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var completeCapability = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10)))
            {
                reports.SharedBudgetProbe = async token =>
                {
                    checkingCapability.SetResult();
                    return await completeCapability.Task.WaitAsync(token);
                };
                var key = Guid.NewGuid();
                var pending = desktopRuns.EnqueueDesktopTestAsync(desktopActor, desktop, key, "node", timeout.Token);
                try
                {
                    await checkingCapability.Task.WaitAsync(timeout.Token);
                    await using var closeScope = server.Scope();
                    await closeScope.ServiceProvider.GetRequiredService<WorkspaceSessions>().CloseAsync(desktopActor,
                        registered.Id, paired.SessionId, WorkspaceSessions.Closed, timeout.Token);
                    completeCapability.SetResult(true);
                    await Assert.ThrowsAsync<UnauthorizedAccessException>(() => pending);
                    Assert.False(await inspection.OperationJobs.AnyAsync(row => row.IdempotencyKey == key.ToString("D")));
                    await Assert.ThrowsAsync<UnauthorizedAccessException>(() => desktopRuns.CancelDesktopTestAsync(
                        desktopActor, desktop, activeTest.RunId, timeout.Token));
                }
                finally
                {
                    completeCapability.TrySetCanceled();
                    reports.SharedBudgetProbe = null;
                }
            }
            Console.WriteLine("INBOX_PHASE=workspace-desktop-test-postgres-closed-pairing-fences-queue-and-cancel");

            var beforeDowngrade = await Queue(test, Guid.NewGuid());
            reports.SharedBudgetEnabled = false;
            await Tick<WorkspaceRunDispatcher>(dispatcher => dispatcher.TickAsync(CancellationToken.None));
            Assert.Equal("WORKSPACE_RUN_AGENT_SHARED_BUDGET_REQUIRED", (await Read(beforeDowngrade.RunId)).ErrorCode);
            Assert.Equal(2, reports.Starts);
            using (var exclusiveConflict = await Submit(test, Guid.NewGuid()))
                Assert.Equal(HttpStatusCode.Conflict, exclusiveConflict.StatusCode);
            Assert.True((await Cancel(activeIde.RunId)).CancellationRequested);
            await Tick<WorkspaceRunDispatcher>(dispatcher => dispatcher.TickAsync(CancellationToken.None));
            Assert.Equal("Cancelled", (await Read(activeIde.RunId)).HostStatus);

            await migrator.MigrateAsync("20261207093038_DevelopmentWorkspaceSessions");
            await inspection.Database.MigrateAsync();
            Assert.Equal(2, await inspection.WorkspaceRunIntents.CountAsync(row =>
                activeIds.Contains(row.Id) && row.UseSharedBudget && row.FinishedAtUtc != null));
            Assert.False(inspection.Database.HasPendingModelChanges());
            Console.WriteLine("INBOX_PHASE=workspace-run-shared-budget-real-http-postgres-parallel-legacy-downgrade-and-cancel");

            Task<HttpResponseMessage> Submit(WorkspaceRunInput input, Guid key) =>
                Send(owner, HttpMethod.Post, path + "/runs", ownerCsrf, input, key);

            async Task<WorkspaceRunView> Queue(WorkspaceRunInput input, Guid key)
            {
                using var response = await Submit(input, key);
                Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
                return Assert.IsType<WorkspaceRunView>(await response.Content.ReadFromJsonAsync<WorkspaceRunView>());
            }

            async Task<WorkspaceRunView> Cancel(Guid id)
            {
                using var response = await Send(owner, HttpMethod.Post, path + $"/runs/{id:D}/cancel", ownerCsrf);
                Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
                return Assert.IsType<WorkspaceRunView>(await response.Content.ReadFromJsonAsync<WorkspaceRunView>());
            }

            async Task<WorkspaceRunView> Read(Guid id) =>
                Assert.IsType<WorkspaceRunView>(await owner.GetFromJsonAsync<WorkspaceRunView>(path + $"/runs/{id:D}"));
        }

        async Task Tick<T>(Func<T, Task> action) where T : notnull
        {
            await using var scope = server.Scope();
            await action(scope.ServiceProvider.GetRequiredService<T>());
        }
        static async Task<HttpResponseMessage> Send(HttpClient client, HttpMethod method, string url, string? csrf,
            object? body = null, Guid? key = null)
        {
            using var request = Write(client, method, url, csrf, body is null ? null : JsonContent.Create(body), key?.ToString("D"));
            return await client.SendAsync(request);
        }
    }

    private sealed class LifecycleKey : IDisposable
    {
        private readonly DirectoryInfo _directory = System.IO.Directory.CreateTempSubdirectory("wd-lifecycle-key-");
        public IConfiguration Configuration { get; }
        public LifecycleKey()
        {
            var path = Path.Combine(_directory.FullName, "key");
            File.WriteAllBytes(path, RandomNumberGenerator.GetBytes(32));
            Configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
                { ["Agent:CapabilityKeyFile"] = path }).Build();
        }
        public void Dispose() => _directory.Delete(recursive: true);
    }
    private sealed class LifecycleStorage : IWorkspaceStorageGateway
    {
        public Task AllocateAsync(TerminalActor actor, WorkspaceDefinition workspace, CancellationToken token) => Task.CompletedTask;
        public Task AttestAsync(TerminalActor actor, WorkspaceDefinition workspace, CancellationToken token) => Task.CompletedTask;
    }
    private sealed class LifecycleDirectory : IPrivilegedIdentityDirectory
    {
        public Guid Group { get; } = Guid.NewGuid();
        public bool OwnerDeleted { get; set; }
        public bool FirstAdministrator { get; set; } = true;
        public Task<CurrentUserDto> ResolveForPrivilegedActionAsync(string subject, string? name, CancellationToken token)
        {
            if (subject == "developer-subject" && OwnerDeleted) throw new UnauthorizedAccessException();
            return Task.FromResult(new CurrentUserDto(subject, name, subject == "developer-subject" ? [Group.ToString("D")] : [],
                subject == "recovery-admin" || subject == "admin-subject" && FirstAdministrator, DateTimeOffset.UtcNow.AddHours(1)));
        }
    }
    private sealed class LifecycleHost : IWorkspaceLifecycleGateway
    {
        private long _epoch = 1;
        private string _state = "Active";
        private Guid _operation;
        public int Effects { get; private set; }
        public bool LoseReply { get; set; }
        public Action? AfterApply { get; set; }
        public string? LastOperator { get; private set; }
        public string? LastOwner { get; private set; }
        public Task<WorkspaceLifecycleHostProof> PlanAsync(TerminalActor actor, WorkspaceDefinition workspace, string action, CancellationToken token) =>
            Task.FromResult(new WorkspaceLifecycleHostProof(workspace.Id, action, _epoch, _state, new string('c', 64), new string('d', 64)));
        public Task<WorkspaceLifecycleHostProof> ApplyAsync(TerminalActor actor, WorkspaceDefinition workspace,
            WorkspaceLifecyclePlan plan, Guid operationId, CancellationToken token)
        {
            LastOperator = actor.Subject; LastOwner = workspace.OwnerSubject;
            if (_operation != operationId)
            {
                Assert.Equal(plan.ExpectedVersion, _epoch);
                _epoch++; _state = plan.Action == "stop" ? "Stopped" : "Active"; _operation = operationId; Effects++;
            }
            if (LoseReply) { LoseReply = false; throw new WorkspaceLifecycleException(WorkspaceLifecycleFailure.Retryable); }
            AfterApply?.Invoke();
            return Task.FromResult(new WorkspaceLifecycleHostProof(workspace.Id, plan.Action, _epoch, _state,
                plan.HostPlanSha256, plan.StorageProofSha256));
        }
    }
    private sealed class LifecycleSource : IWorkspaceSourceGateway
    {
        public int Aborts { get; private set; }
        public Task AcquireGitAsync(WorkspaceSourceClaim claim, Func<WorkspaceGitProof, CancellationToken, Task> bind,
            Func<int, byte[], CancellationToken, Task> append, CancellationToken token) => throw new NotSupportedException();
        public Task<WorkspaceSourceObservation> StageSourceAsync(WorkspaceSourceClaim claim, IAsyncEnumerable<ReadOnlyMemory<byte>> chunks, CancellationToken token) => throw new NotSupportedException();
        public Task<WorkspaceSourceObservation> InspectSourceAsync(WorkspaceSourceClaim claim, CancellationToken token) => throw new WorkspaceSourceException(WorkspaceSourceFailure.Missing);
        public Task<WorkspaceSourceObservation> PublishSourceAsync(WorkspaceSourceClaim claim, WorkspaceSourcePlan plan, CancellationToken token) => throw new NotSupportedException();
        public Task<WorkspaceSourceObservation> DiscardSourceAsync(WorkspaceSourceClaim claim, WorkspaceSourcePlan plan, CancellationToken token) => throw new NotSupportedException();
        public Task AbortSourceAsync(WorkspaceSourceClaim claim, CancellationToken token) { Aborts++; return Task.CompletedTask; }
    }
}
