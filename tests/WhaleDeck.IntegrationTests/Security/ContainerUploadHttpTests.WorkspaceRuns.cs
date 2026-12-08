using System.Collections.Immutable;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using WhaleDeck.Application.Abstractions;
using WhaleDeck.Application.Development;
using WhaleDeck.Application.Models;
using WhaleDeck.Infrastructure.Persistence;
using WhaleDeck.Worker;

namespace WhaleDeck.IntegrationTests.Security;

public sealed partial class ContainerUploadHttpTests
{
    internal static async Task RunWorkspaceJobsInPostgres(DbContextOptions<PlatformDbContext> options)
    {
        var directory = new WorkspaceReportHttpFixture();
        var clock = new WorkspaceRunClock();
        var runner = new WorkspaceRunAgentFixture();
        await using var inspection = new PlatformDbContext(options);
        var workspace = await inspection.DevelopmentWorkspaces.AsNoTracking()
            .SingleAsync(row => row.OwnerSubject == "developer-subject" && row.State == WorkspaceStorageAllocation.Allocated);
        var registeredEnvironment = DevelopmentWorkspaces.DecodeEnvironment(workspace.EnvironmentJson, workspace.EnvironmentSha256);
        var policy = new WorkspaceRegistrationPolicy { StorageRootIds = [workspace.StorageRootId], CreateGroupIds = [directory.Group] };
        void Configure(IServiceCollection services)
        {
            services.AddSingleton<TimeProvider>(clock);
            services.AddSingleton(policy);
            services.AddSingleton<IPrivilegedIdentityDirectory>(directory);
            services.AddSingleton<IWorkspaceRunnerGateway>(runner);
            services.AddSingleton<IWorkspaceTestArtifactGateway>(runner);
            services.AddScoped(_ => new PlatformDbContext(options));
            services.AddScoped<IDevelopmentWorkspaceRegistry, DevelopmentWorkspaceRegistry>();
            services.AddScoped<IWorkspaceReportAccess, WorkspaceReportAccessRepository>();
            services.AddScoped<WorkspaceReportAuthorization>();
            services.AddScoped<DevelopmentWorkspaces>();
            services.AddScoped<WorkspaceRuns>();
            services.AddScoped<IWorkspaceRunStore, WorkspaceRunRepository>();
            services.AddScoped<IWorkspaceRunReportWork, WorkspaceRunRepository>();
            services.AddScoped<IWorkspaceRunReportStore, WorkspaceRunReportRepository>();
            services.AddScoped<IWorkspaceCollectedReportStore, WorkspaceRunReportRepository>();
            services.AddScoped<IWorkspaceRunReportReadAudit, WorkspaceRunReportReadAudit>();
            services.AddScoped<WorkspaceRunReportDownloads>();
            services.AddScoped<WorkspaceRunReportPipeline>();
            services.AddScoped<WorkspaceRunDispatcher>();
        }
        await using var original = await Fixture.Start(Configure);
        using var developer = await original.Client("developer-subject", false, TimeSpan.FromHours(1));
        using var admin = await original.Client("admin-subject", true, TimeSpan.FromHours(1));
        var csrf = await Csrf(developer);
        var adminCsrf = await Csrf(admin);
        var path = $"/api/v1/development/workspaces/{workspace.Id:D}/runs";
        var input = new WorkspaceRunInput("node", "test");
        using (var denied = await Enqueue(admin, adminCsrf, input, Guid.NewGuid()))
            Assert.Equal(HttpStatusCode.NotFound, denied.StatusCode);
        using (var denied = await Enqueue(developer, null, input, Guid.NewGuid()))
            Assert.Equal(HttpStatusCode.BadRequest, denied.StatusCode);
        using (var unsafeInput = await Enqueue(developer, csrf, new { input.Runtime, input.Task, argv = (string[])["/bin/sh"] }, Guid.NewGuid()))
            Assert.Equal(HttpStatusCode.BadRequest, unsafeInput.StatusCode);

        var idempotency = Guid.NewGuid();
        var pair = await Task.WhenAll(Enqueue(developer, csrf, input, idempotency), Enqueue(developer, csrf, input, idempotency));
        using var first = pair[0];
        using var second = pair[1];
        var run = await Accepted(first);
        Assert.Equal(run.RunId, (await Accepted(second)).RunId);
        var queuedActivity = Assert.IsType<WorkspaceRunActivity>((await Read(run.RunId)).Activity);
        Assert.False(queuedActivity.IsSettled);
        var queuedEvent = Assert.Single(queuedActivity.Items);
        Assert.Equal("Queued", queuedEvent.Kind);
        Assert.Null(queuedActivity.NextAfter);
        await inspection.OperationJobEvents.Where(item => item.JobId == run.RunId && item.Sequence == queuedEvent.Sequence)
            .ExecuteUpdateAsync(update => update.SetProperty(item => item.DetailJson, "{\"private\":\"synthetic-internal-progress-detail\"}"));
        Assert.DoesNotContain("synthetic-internal-progress-detail",
            await developer.GetStringAsync($"{path}/{run.RunId:D}"), StringComparison.Ordinal);
        using (var malformed = await developer.GetAsync($"{path}/{run.RunId:D}?afterEvent=-1"))
            Assert.Equal(HttpStatusCode.BadRequest, malformed.StatusCode);
        using (var conflict = await Enqueue(developer, csrf, new WorkspaceRunInput("dotnet", "test"), idempotency))
            Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        using (var busy = await Enqueue(developer, csrf, input, Guid.NewGuid()))
            Assert.Equal(HttpStatusCode.Conflict, busy.StatusCode);
        using (var readOther = await admin.GetAsync($"{path}/{run.RunId:D}"))
            Assert.Equal(HttpStatusCode.NotFound, readOther.StatusCode);
        await Assert.ThrowsAsync<InvalidOperationException>(() => new JobRepository(inspection)
            .RequestCancellationAsync(run.RunId, "admin-subject", CancellationToken.None));

        await Task.WhenAll(Tick(original.Scope()), Tick(original.Scope()));
        Assert.Equal(1, runner.Starts);
        var running = await Read(run.RunId, queuedEvent.Sequence);
        Assert.Equal("Running", running.State);
        Assert.Equal("DispatchCommitted", Assert.Single(running.Activity!.Items).Kind);
        Assert.False(running.Activity.IsSettled);
        clock.Advance(5);
        await using var originalScope = original.Scope();
        var workerServices = new ServiceCollection();
        Configure(workerServices);
        workerServices.AddSingleton(originalScope.ServiceProvider.GetRequiredService<ILoginSessionRegistry>());
        await using var restarted = workerServices.BuildServiceProvider();
        runner.InterruptOnObserve = true;
        using (var hosted = new WorkspaceRunWorker(restarted.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<WorkspaceRunWorker>.Instance))
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            await hosted.StartAsync(timeout.Token);
            while ((await Read(run.RunId)).CompletedAtUtc is null)
                await Task.Delay(TimeSpan.FromMilliseconds(50), timeout.Token);
            await hosted.StopAsync(timeout.Token);
        }
        var recovered = await Read(run.RunId);
        Assert.Equal("Interrupted", recovered.HostStatus);
        Assert.Equal("Failed", recovered.State);
        Assert.Equal(["Queued", "DispatchCommitted", "Interrupted"], recovered.Activity!.Items.Select(item => item.Kind));
        Assert.Equal(1, runner.Starts);
        Assert.Equal(1, runner.Reclaims);

        var queued = await NewRun();
        using (var canceled = await Cancel(queued.RunId))
            Assert.Equal("CanceledBeforeDispatch", (await Accepted(canceled)).Phase);
        Assert.Equal(["Queued", "CanceledBeforeDispatch"], (await Read(queued.RunId)).Activity!.Items.Select(item => item.Kind));
        await Tick(restarted.CreateAsyncScope());
        Assert.Equal(1, runner.Starts);

        var revokedBefore = await NewRun();
        directory.LiveMembership = false;
        await Tick(restarted.CreateAsyncScope());
        directory.LiveMembership = true;
        Assert.Equal("CanceledBeforeDispatch", (await Read(revokedBefore.RunId)).Phase);
        Assert.Equal(1, runner.Starts);

        var active = await NewRun();
        await Tick(restarted.CreateAsyncScope());
        clock.Advance(5);
        directory.LiveMembership = false;
        await Tick(restarted.CreateAsyncScope());
        directory.LiveMembership = true;
        Assert.Equal("Cancelled", (await Read(active.RunId)).HostStatus);
        Assert.Equal(2, runner.Starts);
        Assert.Equal(1, runner.Cancels);

        var activeCancel = await NewRun();
        await Tick(restarted.CreateAsyncScope());
        using (var requested = await Cancel(activeCancel.RunId))
            Assert.True((await Accepted(requested)).CancellationRequested);
        await Tick(restarted.CreateAsyncScope());
        Assert.Equal("Cancelled", (await Read(activeCancel.RunId)).HostStatus);
        Assert.Equal(3, runner.Starts);
        Assert.Equal(2, runner.Cancels);

        var missing = await NewRun();
        await using (var killedWorker = original.Scope())
        {
            var repository = killedWorker.ServiceProvider.GetRequiredService<IWorkspaceRunStore>();
            var claim = Assert.IsType<WorkspaceRunClaim>(await repository.ClaimAsync(CancellationToken.None));
            Assert.Equal(missing.RunId, claim.Run.RunId);
            Assert.True(await repository.EnterDispatchAsync(claim, CancellationToken.None));
        }
        clock.Advance(41);
        runner.InterruptOnObserve = false;
        await Tick(restarted.CreateAsyncScope());
        Assert.Equal("Running", (await Read(missing.RunId)).State);
        clock.Advance(511);
        await Tick(restarted.CreateAsyncScope());
        Assert.Equal("ResultUnknown", (await Read(missing.RunId)).Phase);
        Assert.Equal(3, runner.Starts);

        var events = await inspection.OperationJobEvents.AsNoTracking().Where(row => row.JobId == run.RunId)
            .OrderBy(row => row.Sequence).ToArrayAsync();
        Assert.Equal(["WORKSPACE_RUN_QUEUED", "WORKSPACE_RUN_DISPATCH_COMMITTED", "WORKSPACE_RUN_INTERRUPTED"],
            events.Select(row => row.MessageCode));
        Assert.Equal(1, await inspection.AuditEvents.CountAsync(row => row.JobId == run.RunId && row.Action == "development.workspace.run.enqueue"));
        Assert.Equal(1, await inspection.AuditEvents.CountAsync(row => row.JobId == run.RunId && row.Action == "development.workspace.run.settle"));
        Assert.False(await inspection.WorkspaceRunIntents.AnyAsync(row => row.FinishedAtUtc == null));
        Console.WriteLine("INBOX_PHASE=workspace-run-real-http-postgres-single-dispatch-restart-reclaim-and-revocation");

        for (var i = 0; i < 6; i++) await TickReport(restarted.CreateAsyncScope());
        Assert.Equal(6, await inspection.WorkspaceRunIntents.CountAsync(row => row.ReportStage == "Complete"));
        Assert.Equal(0, runner.ArtifactReads);
        var skippedReport = await developer.GetFromJsonAsync<JsonElement>($"{path}/{queued.RunId:D}/report/json");
        Assert.Equal("Canceled", skippedReport.GetProperty("outcome").GetString());
        Assert.Equal("Skipped", skippedReport.GetProperty("steps")[0].GetProperty("outcome").GetString());
        var unknownReport = await developer.GetFromJsonAsync<JsonElement>($"{path}/{missing.RunId:D}/report/json");
        Assert.Equal("Unknown", unknownReport.GetProperty("outcome").GetString());

        runner.ObserveFinished = true;
        var reportRun = await NewRun();
        await Tick(restarted.CreateAsyncScope());
        clock.Advance(5);
        await Tick(restarted.CreateAsyncScope());
        Assert.Equal("Pending", (await Read(reportRun.RunId)).ReportStatus);
        Assert.Equal("TaskFailed", (await Read(reportRun.RunId)).Phase);
        Assert.Equal("WORKSPACE_RUN_TASK_FAILED", (await Read(reportRun.RunId)).ErrorCode);
        await inspection.Database.ExecuteSqlRawAsync("""
            CREATE FUNCTION qa_workspace_report_reject() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN RAISE EXCEPTION 'qa_report_write_failure'; END $$;
            CREATE TRIGGER qa_workspace_report_reject BEFORE INSERT ON workspace_run_reports
                FOR EACH ROW EXECUTE FUNCTION qa_workspace_report_reject()
            """);
        try
        {
            var failed = await Assert.ThrowsAsync<PostgresException>(() => TickReport(restarted.CreateAsyncScope()));
            Assert.Equal("qa_report_write_failure", failed.MessageText);
            Assert.Equal("Collect", await Stage(reportRun.RunId));
            Assert.False(await inspection.WorkspaceRunReports.AnyAsync(row => row.RunId == reportRun.RunId));
            Assert.Equal(0, runner.RetireCalls);
        }
        finally
        {
            await inspection.Database.ExecuteSqlRawAsync("""
                DROP TRIGGER qa_workspace_report_reject ON workspace_run_reports;
                DROP FUNCTION qa_workspace_report_reject()
                """);
        }
        clock.Advance(41);
        await Task.WhenAll(TickReport(restarted.CreateAsyncScope()), TickReport(restarted.CreateAsyncScope()));
        Assert.Equal("Retire", await Stage(reportRun.RunId));
        Assert.Equal("Available", (await Read(reportRun.RunId)).ReportStatus);
        Assert.Equal(2, runner.ArtifactReads);
        runner.RetireProbe = async id =>
        {
            await using var connection = new PlatformDbContext(options);
            Assert.True(await connection.WorkspaceRunReports.AnyAsync(row => row.RunId == id && row.JsonContent != null && row.MarkdownContent != null));
        };
        runner.LoseRetirementReply = true;
        await RunReportWorkerUntil(async () => runner.RetireCalls == 1 && !await inspection.WorkspaceRunIntents
            .AnyAsync(row => row.Id == reportRun.RunId && row.Lease != null));
        Assert.Equal("Retire", await Stage(reportRun.RunId));
        var stored = await Read(reportRun.RunId);
        Assert.Equal(1, stored.ExitCode);
        Assert.False(stored.Activity!.IsSettled);
        Assert.Equal(["Queued", "DispatchCommitted", "TaskFailed", "ReportStored"], stored.Activity.Items.Select(item => item.Kind));
        clock.Advance(16);
        await RunReportWorkerUntil(async () => await Stage(reportRun.RunId) == "Complete");
        Assert.Equal(2, runner.RetireCalls);
        Assert.Equal(1, runner.RetireEffects);
        var retired = await Read(reportRun.RunId, stored.Activity.Items[^1].Sequence);
        Assert.True(retired.Activity!.IsSettled);
        Assert.Equal("ReportArtifactRetired", Assert.Single(retired.Activity.Items).Kind);
        Assert.Equal(5, (await Read(reportRun.RunId)).Activity!.Items.Length);

        using var jsonResponse = await developer.GetAsync($"{path}/{reportRun.RunId:D}/report/json");
        jsonResponse.EnsureSuccessStatusCode();
        var data = await jsonResponse.Content.ReadAsByteArrayAsync();
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(data)), jsonResponse.Headers.GetValues("X-Content-SHA256").Single());
        var export = JsonSerializer.Deserialize<JsonElement>(data);
        Assert.Equal(reportRun.RunId, export.GetProperty("runId").GetGuid());
        Assert.Equal(JsonValueKind.Null, export.GetProperty("source").GetProperty("fingerprint").ValueKind);
        var reportTest = export.GetProperty("steps")[0].GetProperty("tests")[0];
        Assert.Equal("Matched", reportTest.GetProperty("integrity").GetString());
        Assert.Equal(1, reportTest.GetProperty("result").GetProperty("counts").GetProperty("failed").GetInt32());
        Assert.DoesNotContain("synthetic-private-test-data", Encoding.UTF8.GetString(data), StringComparison.Ordinal);
        Assert.DoesNotContain("synthetic-private-test-data",
            await developer.GetStringAsync($"{path}/{reportRun.RunId:D}/report/markdown"), StringComparison.Ordinal);
        directory.LiveMembership = false;
        using (var revokedProgress = await developer.GetAsync($"{path}/{reportRun.RunId:D}"))
            Assert.Equal(HttpStatusCode.Forbidden, revokedProgress.StatusCode);
        using (var revoked = await developer.GetAsync($"{path}/{reportRun.RunId:D}/report/json"))
            Assert.Equal(HttpStatusCode.Forbidden, revoked.StatusCode);
        directory.LiveMembership = true;

        runner.CorruptArtifact = true;
        var suspect = await NewRun();
        await Tick(restarted.CreateAsyncScope());
        clock.Advance(5);
        await Tick(restarted.CreateAsyncScope());
        await TickReport(restarted.CreateAsyncScope());
        Assert.Equal("Attention", await Stage(suspect.RunId));
        var attention = await Read(suspect.RunId);
        Assert.Equal("ArtifactAttention", attention.ReportStatus);
        Assert.True(attention.Activity!.IsSettled);
        Assert.Equal("ReportStoredAttention", attention.Activity.Items[^1].Kind);
        await TickReport(restarted.CreateAsyncScope());
        Assert.Equal(2, runner.RetireCalls);
        Assert.Equal(1, await inspection.AuditEvents.CountAsync(row => row.JobId == reportRun.RunId &&
            row.Action == "development.workspace.report.collect"));
        Assert.Equal(1, await inspection.AuditEvents.CountAsync(row => row.JobId == reportRun.RunId &&
            row.Action == "development.workspace.report.retire"));
        Console.WriteLine("INBOX_PHASE=workspace-report-real-postgres-atomic-stage-recovery-redaction-and-owner-download");
        Console.WriteLine("INBOX_PHASE=workspace-run-activity-real-http-postgres-cursor-restart-and-report-retry");

        var firstPage = Assert.IsType<WorkspaceRunPage>(await developer.GetFromJsonAsync<WorkspaceRunPage>(path + "?take=2"));
        Assert.Equal([suspect.RunId, reportRun.RunId], firstPage.Items.Select(item => item.RunId));
        Assert.Equal(reportRun.RunId, firstPage.NextAfter);
        var secondPage = Assert.IsType<WorkspaceRunPage>(await developer.GetFromJsonAsync<WorkspaceRunPage>(
            path + $"?take=2&after={firstPage.NextAfter:D}"));
        Assert.Equal(2, secondPage.Items.Length);
        Assert.DoesNotContain(secondPage.Items, row => firstPage.Items.Any(first => row.RunId == first.RunId));
        using (var unknownCursor = await developer.GetAsync(path + $"?after={Guid.NewGuid():D}"))
            Assert.Equal(HttpStatusCode.NotFound, unknownCursor.StatusCode);
        using (var wrongOwner = await admin.GetAsync(path))
            Assert.Equal(HttpStatusCode.NotFound, wrongOwner.StatusCode);
        Console.WriteLine("INBOX_PHASE=workspace-run-history-real-http-postgres-owner-keyset");

        runner.CorruptArtifact = false;
        runner.TrxBundleEnabled = true;
        using var bundleResponse = await Enqueue(developer, csrf, new WorkspaceRunInput("dotnet", "test"), Guid.NewGuid());
        var bundleRun = await Accepted(bundleResponse);
        await Tick(restarted.CreateAsyncScope());
        clock.Advance(5);
        await Tick(restarted.CreateAsyncScope());
        await TickReport(restarted.CreateAsyncScope());
        Assert.Equal("Retire", await Stage(bundleRun.RunId));
        await TickReport(restarted.CreateAsyncScope());
        Assert.Equal("Complete", await Stage(bundleRun.RunId));
        var bundleReport = await developer.GetFromJsonAsync<JsonElement>($"{path}/{bundleRun.RunId:D}/report/json");
        var bundleTest = bundleReport.GetProperty("steps")[0].GetProperty("tests")[0];
        Assert.Equal("Matched", bundleTest.GetProperty("integrity").GetString());
        var result = bundleTest.GetProperty("result");
        Assert.Equal("Parsed", result.GetProperty("state").GetString());
        var counts = result.GetProperty("counts");
        Assert.Equal(2, counts.GetProperty("total").GetInt32());
        Assert.Equal(1, counts.GetProperty("passed").GetInt32());
        Assert.Equal(1, counts.GetProperty("failed").GetInt32());
        Assert.DoesNotContain("bundle-fixture-private", bundleReport.GetRawText());
        directory.LiveMembership = false;
        using (var bundleDenied = await developer.GetAsync($"{path}/{bundleRun.RunId:D}/report/json"))
            Assert.Equal(HttpStatusCode.Forbidden, bundleDenied.StatusCode);
        directory.LiveMembership = true;
        Console.WriteLine("INBOX_PHASE=workspace-trx-bundle-real-http-postgres-persist-retire-and-owner-download");

        runner.CoverageEnabled = true;
        runner.SourceEnabled = true;
        runner.DiagnosticsEnabled = true;
        runner.DependencyLocksEnabled = true;
        runner.SharedBudgetEnabled = true;
        using (var unsupported = await Enqueue(developer, csrf, new WorkspaceRunInput("python", "test"), Guid.NewGuid()))
            Assert.Equal(HttpStatusCode.Conflict, unsupported.StatusCode);
        runner.PythonTestsEnabled = true;
        using var ordinary = await original.Client("ordinary-subject", false, TimeSpan.FromHours(1));
        foreach (var (runtime, coverageFormat, coverageCommand) in new[]
        {
            ("node", "Lcov", "--test-reporter=lcov"),
            ("dotnet", "Cobertura", "--collect 'XPlat Code Coverage'"),
            ("python", "Cobertura", "--cov-report=xml:\"$wd_result_dir/coverage.cobertura.xml\"")
        })
        {
            using var coverageQueued = await Enqueue(developer, csrf, new WorkspaceRunInput(runtime, "test"), Guid.NewGuid());
            var coverageRun = await Accepted(coverageQueued);
            var resourcesPath = $"{path}/{coverageRun.RunId:D}/resources";
            if (runtime == "node")
            {
                Assert.Equal("Pending", (await developer.GetFromJsonAsync<WorkspaceRunResources>(resourcesPath))?.State);
                using var foreignResources = await admin.GetAsync(resourcesPath);
                Assert.Equal(HttpStatusCode.NotFound, foreignResources.StatusCode);
            }
            await Tick(restarted.CreateAsyncScope());
            if (runtime == "node")
            {
                var live = Assert.IsType<WorkspaceRunResources>(await developer.GetFromJsonAsync<WorkspaceRunResources>(resourcesPath));
                Assert.Equal("Live", live.State);
                Assert.Equal(new WorkspaceResourcePoint(220, 50000, 90000), live.Timeline!.Points[^1]);
                Assert.Equal(new WorkspaceOutputEvent(1, 200, "stderr", "CompilerWarning", "CS0103", null),
                    Assert.Single(live.Output!.Items));
                runner.OnResourceRead = () => directory.LiveMembership = false;
                try
                {
                    // Revoke during the host RPC. The fresh authorization
                    // check must discard samples already returned by the Agent.
                    using var revokedResources = await developer.GetAsync(resourcesPath);
                    Assert.Equal(HttpStatusCode.Forbidden, revokedResources.StatusCode);
                    Assert.DoesNotContain("CS0103", await revokedResources.Content.ReadAsStringAsync());
                }
                finally
                {
                    directory.LiveMembership = true;
                    runner.OnResourceRead = null;
                }
            }
            clock.Advance(5);
            await Tick(restarted.CreateAsyncScope());
            if (runtime == "node")
            {
                var ended = Assert.IsType<WorkspaceRunResources>(await developer.GetFromJsonAsync<WorkspaceRunResources>(resourcesPath));
                Assert.Equal("Ended", ended.State);
                Assert.Null(ended.Timeline);
                Assert.Null(ended.Output);
            }
            await TickReport(restarted.CreateAsyncScope());
            Assert.Equal("Retire", await Stage(coverageRun.RunId));
            await TickReport(restarted.CreateAsyncScope());
            Assert.Equal("Complete", await Stage(coverageRun.RunId));
            var reportPath = $"{path}/{coverageRun.RunId:D}/report";
            var reportJson = await developer.GetFromJsonAsync<JsonElement>(reportPath + "/json");
            var environment = reportJson.GetProperty("environment");
            Assert.Equal(workspace.EnvironmentSha256, environment.GetProperty("digest").GetString());
            Assert.Equal(workspace.Version, environment.GetProperty("version").GetInt64());
            var runtimeTools = environment.GetProperty("tools").EnumerateArray().ToArray();
            Assert.Equal(registeredEnvironment.Runtimes.Select(pin => (pin.Key, pin.Version, pin.Image.Split('@')[1])),
                runtimeTools.Select(tool => (tool.GetProperty("name").GetString()!, tool.GetProperty("version").GetString()!,
                    tool.GetProperty("imageDigest").GetString()!)));
            Assert.All(registeredEnvironment.Runtimes, pin => Assert.DoesNotContain(pin.Image, environment.GetRawText()));
            var reproduction = reportJson.GetProperty("reproduction");
            Assert.Equal(runtime, reproduction.GetProperty("runtime").GetString());
            Assert.Equal("test", reproduction.GetProperty("task").GetString());
            var script = Assert.IsType<string>(reproduction.GetProperty("script").GetString());
            Assert.Contains("wd_result_dir=\"$(mktemp -d)\"", script);
            Assert.DoesNotContain("/tmp/whaledeck-results", script);
            Assert.Contains(coverageCommand, script);
            var observed = reportJson.GetProperty("diagnostics").GetProperty("observations");
            Assert.Equal(2_000_000, observed.GetProperty("outputBytes").GetInt64());
            Assert.True(observed.GetProperty("scanLimited").GetBoolean());
            Assert.Equal(123456, observed.GetProperty("resourceMaxima").GetProperty("memory.peak:bytes").GetInt64());
            var resources = observed.GetProperty("resourceTimeline");
            Assert.False(resources.GetProperty("limited").GetBoolean());
            Assert.Collection(resources.GetProperty("points").EnumerateArray(),
                first => Assert.Equal(0, first.GetProperty("elapsedMs").GetInt32()),
                last =>
                {
                    Assert.Equal(220, last.GetProperty("elapsedMs").GetInt32());
                    Assert.Equal(50000, last.GetProperty("cpuUsageUsec").GetInt64());
                    Assert.Equal(90000, last.GetProperty("memoryCurrentBytes").GetInt64());
                });
            Assert.Equal("CS0103", observed.GetProperty("untrustedErrorCodes")[0].GetString());
            if (runtime == "dotnet")
            {
                var position = observed.GetProperty("locations").GetProperty("items")[0];
                Assert.Equal("src/源码.cs", position.GetProperty("file").GetString());
                Assert.Equal(21, position.GetProperty("line").GetInt32());
                Assert.Equal(4, position.GetProperty("column").GetInt32());
                var frame = observed.GetProperty("stackFrames").GetProperty("items")[0];
                Assert.Equal("src/Case.cs", frame.GetProperty("file").GetString());
                Assert.Equal(10, frame.GetProperty("line").GetInt32());
                Assert.False(frame.TryGetProperty("column", out _));
            }
            else if (runtime == "node")
            {
                Assert.False(observed.TryGetProperty("locations", out _));
                var frame = observed.GetProperty("stackFrames").GetProperty("items")[0];
                Assert.Equal("src/测试.mjs", frame.GetProperty("file").GetString());
                Assert.Equal(7, frame.GetProperty("line").GetInt32());
                Assert.Equal(12, frame.GetProperty("column").GetInt32());
            }
            else
            {
                Assert.False(observed.TryGetProperty("locations", out _));
                var frame = observed.GetProperty("stackFrames").GetProperty("items")[0];
                Assert.Equal("tests/示例 case.py", frame.GetProperty("file").GetString());
                Assert.Equal(17, frame.GetProperty("line").GetInt32());
                Assert.False(frame.TryGetProperty("column", out _));
                Assert.Contains("--tb=native", script);
            }
            var source = reportJson.GetProperty("source");
            Assert.Equal(new string('d', 64), source.GetProperty("fingerprint").GetString());
            Assert.True(source.GetProperty("changedDuringRun").GetBoolean());
            var locks = source.GetProperty("dependencyLocks");
            Assert.False(locks.GetProperty("limited").GetBoolean());
            var dependencyLock = Assert.Single(locks.GetProperty("files").EnumerateArray());
            Assert.Equal("前端/pnpm-lock.yaml", dependencyLock.GetProperty("file").GetString());
            Assert.Equal(new string('e', 64), dependencyLock.GetProperty("sha256").GetString());
            Assert.Equal(JsonValueKind.Null, source.GetProperty("gitCommit").ValueKind);
            Assert.Equal(JsonValueKind.Null, source.GetProperty("dirty").ValueKind);
            var step = reportJson.GetProperty("steps")[0];
            Assert.Equal(64, step.GetProperty("collectionSha256").GetString()!.Length);
            var covered = step.GetProperty("tests");
            Assert.Equal(runtime == "dotnet" ? 3 : 2, covered.GetArrayLength());
            Assert.Equal("Parsed", covered[0].GetProperty("result").GetProperty("state").GetString());
            foreach (var item in covered.EnumerateArray().Skip(1))
            {
                Assert.Equal(coverageFormat, item.GetProperty("format").GetString());
                Assert.Equal("Matched", item.GetProperty("integrity").GetString());
                var quantities = item.GetProperty("result").GetProperty("coverage");
                Assert.Equal(1, quantities.GetProperty("lines").GetProperty("covered").GetInt64());
                Assert.Equal(2, quantities.GetProperty("branches").GetProperty("total").GetInt64());
            }
            Assert.DoesNotContain("coverage-fixture-private", reportJson.GetRawText());
            var markdown = await developer.GetStringAsync(reportPath + "/markdown");
            Assert.Contains("启动时的依赖锁文件", markdown);
            Assert.Contains("前端/pnpm-lock.yaml", markdown);
            Assert.Contains(new string('e', 64), markdown);
            Assert.All(registeredEnvironment.Runtimes, pin =>
            {
                Assert.Contains(pin.Image.Split('@')[1], markdown);
                Assert.DoesNotContain(pin.Image, markdown);
            });
            Assert.Contains("## 空间内复现", markdown);
            Assert.Contains(script, markdown);
            Console.WriteLine($"WORKSPACE_REPRODUCTION_{runtime.ToUpperInvariant()}={Convert.ToBase64String(Encoding.UTF8.GetBytes(script))}");
            Assert.Contains("覆盖率工件", markdown);
            Assert.Contains("行覆盖", markdown);
            Assert.Contains("运行诊断", markdown);
            Assert.Contains("CS0103", markdown);
            if (runtime == "dotnet")
            {
                Assert.Contains("src/源码.cs:21:4", markdown);
                Assert.Contains("src/Case.cs:10", markdown);
            }
            else if (runtime == "node") Assert.Contains("src/测试.mjs:7:12", markdown);
            else Assert.Contains("tests/示例 case.py:17", markdown);
            Assert.DoesNotContain("coverage-fixture-private", markdown);
            Assert.Contains("| 220 | 50000 | 90000 |", markdown);
            using var wrongReader = await ordinary.GetAsync(reportPath + "/json");
            Assert.Equal(HttpStatusCode.Forbidden, wrongReader.StatusCode);
            using var wrongWorkspace = await admin.GetAsync(
                $"/api/v1/development/workspaces/{Guid.NewGuid():D}/runs/{coverageRun.RunId:D}/report/json");
            Assert.Equal(HttpStatusCode.NotFound, wrongWorkspace.StatusCode);
            directory.LiveMembership = false;
            using var revokedCoverage = await developer.GetAsync(reportPath + "/markdown");
            Assert.Equal(HttpStatusCode.Forbidden, revokedCoverage.StatusCode);
            directory.LiveMembership = true;
        }

        runner.CorruptArtifact = true;
        runner.OmitDiagnostics = true;
        var corruptCoverage = await NewRun();
        await Tick(restarted.CreateAsyncScope());
        clock.Advance(5);
        await Tick(restarted.CreateAsyncScope());
        await TickReport(restarted.CreateAsyncScope());
        Assert.Equal("Attention", await Stage(corruptCoverage.RunId));
        var corruptReport = await developer.GetFromJsonAsync<JsonElement>($"{path}/{corruptCoverage.RunId:D}/report/json");
        Assert.Equal(JsonValueKind.Null, corruptReport.GetProperty("diagnostics").GetProperty("observations").ValueKind);
        var corruptStep = corruptReport.GetProperty("steps")[0];
        Assert.False(corruptStep.TryGetProperty("collectionSha256", out _));
        Assert.All(corruptStep.GetProperty("tests").EnumerateArray(), item =>
            Assert.Equal("IntegrityFailure", item.GetProperty("collection").GetString()));
        Console.WriteLine("INBOX_PHASE=workspace-coverage-real-http-postgres-owner-download-and-retirement");
        Console.WriteLine("INBOX_PHASE=workspace-diagnostics-real-http-postgres-bounded-and-unavailable");
        Console.WriteLine("INBOX_PHASE=workspace-diagnostic-locations-real-http-postgres-report");
        Console.WriteLine("INBOX_PHASE=workspace-stack-frames-real-http-postgres-report");
        Console.WriteLine("INBOX_PHASE=workspace-node-stack-frames-real-http-postgres-report");
        Console.WriteLine("INBOX_PHASE=workspace-reproduction-real-http-postgres-export");
        Console.WriteLine("INBOX_PHASE=workspace-runtime-pins-real-http-postgres-report");
        Console.WriteLine("INBOX_PHASE=workspace-dependency-locks-real-http-postgres-report");
        Console.WriteLine("INBOX_PHASE=workspace-python-pytest-real-http-postgres-report");
        Console.WriteLine("INBOX_PHASE=workspace-python-stack-frames-real-http-postgres-report");
        Console.WriteLine("INBOX_PHASE=workspace-resource-timeline-real-http-postgres-report");
        Console.WriteLine("INBOX_PHASE=workspace-live-resources-real-http-postgres-rechecked-owner");

        Task<string?> Stage(Guid id) => inspection.WorkspaceRunIntents.AsNoTracking().Where(row => row.Id == id)
            .Select(row => row.ReportStage).SingleAsync();

        async Task RunReportWorkerUntil(Func<Task<bool>> condition)
        {
            using var hosted = new WorkspaceRunReportWorker(restarted.GetRequiredService<IServiceScopeFactory>(),
                NullLogger<WorkspaceRunReportWorker>.Instance);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
            await hosted.StartAsync(timeout.Token);
            while (!await condition()) await Task.Delay(50, timeout.Token);
            await hosted.StopAsync(timeout.Token);
        }

        static async Task TickReport(AsyncServiceScope scope)
        {
            await using var lifetime = scope;
            await scope.ServiceProvider.GetRequiredService<WorkspaceRunReportPipeline>().TickAsync(CancellationToken.None);
        }

        async Task<WorkspaceRunView> NewRun()
        {
            using var response = await Enqueue(developer, csrf, input, Guid.NewGuid());
            return await Accepted(response);
        }

        async Task<HttpResponseMessage> Enqueue(HttpClient client, string? token, object body, Guid key)
        {
            using var request = Write(client, HttpMethod.Post, path, token, JsonContent.Create(body), key.ToString("D"));
            return await client.SendAsync(request);
        }

        async Task<HttpResponseMessage> Cancel(Guid runId)
        {
            using var request = Write(developer, HttpMethod.Post, $"{path}/{runId:D}/cancel", csrf);
            return await developer.SendAsync(request);
        }

        async Task<WorkspaceRunView> Read(Guid runId, long afterEvent = 0) =>
            Assert.IsType<WorkspaceRunView>(await developer.GetFromJsonAsync<WorkspaceRunView>(
                $"{path}/{runId:D}?afterEvent={afterEvent}"));

        static async Task<WorkspaceRunView> Accepted(HttpResponseMessage response)
        {
            Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
            return Assert.IsType<WorkspaceRunView>(await response.Content.ReadFromJsonAsync<WorkspaceRunView>());
        }

        static async Task Tick(AsyncServiceScope scope)
        {
            await using var lifetime = scope;
            await scope.ServiceProvider.GetRequiredService<WorkspaceRunDispatcher>().TickAsync(CancellationToken.None);
        }
    }

    private sealed class WorkspaceRunClock : TimeProvider
    {
        private DateTimeOffset _now = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(int seconds) => _now = _now.AddSeconds(seconds);
    }

    private sealed class WorkspaceRunAgentFixture : IWorkspaceRunnerGateway, IWorkspaceTestArtifactGateway
    {
        private const string Report = """
            <testsuite tests="2" failures="1" errors="0" skipped="0">
              <testcase name="pass"/>
              <testcase name="fail"><failure>synthetic-private-test-data</failure></testcase>
            </testsuite>
            """;
        private int _starts;
        public int Starts => _starts;
        public int Reclaims { get; private set; }
        public int Cancels { get; private set; }
        public bool InterruptOnObserve { get; set; }
        public bool ObserveFinished { get; set; }
        public bool LoseCancelReply { get; set; }
        public bool CorruptArtifact { get; set; }
        public bool LoseRetirementReply { get; set; }
        public bool SharedBudgetEnabled { get; set; }
        public Action? OnResourceRead { get; set; }
        public bool TrxBundleEnabled { get; set; }
        public bool CoverageEnabled { get; set; }
        public bool SourceEnabled { get; set; }
        public bool DiagnosticsEnabled { get; set; }
        public bool DependencyLocksEnabled { get; set; }
        public bool PythonTestsEnabled { get; set; }
        public bool OmitDiagnostics { get; set; }
        public Func<CancellationToken, Task<bool>>? SharedBudgetProbe { get; set; }
        public int ArtifactReads { get; private set; }
        public int RetireCalls { get; private set; }
        public int RetireEffects { get; private set; }
        public Func<Guid, Task>? RetireProbe { get; set; }
        private readonly byte[] _artifact = Encoding.UTF8.GetBytes(Report);
        private readonly byte[] _trxBundle = TrxBundle();

        public Task<bool> SupportsSharedBudgetAsync(CancellationToken token) =>
            SharedBudgetProbe?.Invoke(token) ?? Task.FromResult(SharedBudgetEnabled);

        public Task<bool> SupportsDiagnosticLocationsAsync(CancellationToken token) => Task.FromResult(DiagnosticsEnabled);

        public Task<bool> SupportsStackFramesAsync(CancellationToken token) => Task.FromResult(DiagnosticsEnabled);

        public Task<bool> SupportsNodeStackFramesAsync(CancellationToken token) => Task.FromResult(DiagnosticsEnabled);

        public Task<bool> SupportsPythonStackFramesAsync(CancellationToken token) => Task.FromResult(DiagnosticsEnabled);

        public Task<bool> SupportsDiagnosticsAsync(CancellationToken token) => Task.FromResult(DiagnosticsEnabled);

        public Task<bool> SupportsResourceTimelineAsync(CancellationToken token) => Task.FromResult(DiagnosticsEnabled);

        public Task<bool> SupportsLiveOutputAsync(CancellationToken token) => Task.FromResult(DiagnosticsEnabled);

        public async Task<WorkspaceRunnerTelemetry> ReadLiveTelemetryAsync(TerminalActor actor, WorkspaceDefinition workspace,
            WorkspaceRunCommand command, CancellationToken token)
        {
            Assert.True(command.CaptureOutput);
            var timeline = await ReadLiveResourcesAsync(actor, workspace, command, token);
            return new(timeline, new([new WorkspaceOutputEvent(1, 200, "stderr", "CompilerWarning", "CS0103", null)], false));
        }

        public Task<WorkspaceResourceTimeline?> ReadLiveResourcesAsync(TerminalActor actor, WorkspaceDefinition workspace,
            WorkspaceRunCommand command, CancellationToken token)
        {
            Assert.Equal(actor.Subject, workspace.OwnerSubject);
            Assert.True(command.CaptureResourceTimeline);
            Assert.True(command.UseSharedBudget);
            OnResourceRead?.Invoke();
            return Task.FromResult<WorkspaceResourceTimeline?>(new([new(0, 0, 40000), new(220, 50000, 90000)], false));
        }

        public Task<bool> SupportsSourceAsync(CancellationToken token) => Task.FromResult(SourceEnabled);

        public Task<bool> SupportsDependencyLocksAsync(CancellationToken token) => Task.FromResult(DependencyLocksEnabled);

        public Task<bool> SupportsPythonTestsAsync(CancellationToken token) => Task.FromResult(PythonTestsEnabled);

        public Task<bool> SupportsCoverageAsync(CancellationToken token) => Task.FromResult(CoverageEnabled);

        public Task<bool> SupportsTrxBundleAsync(CancellationToken token) => Task.FromResult(TrxBundleEnabled);

        public Task<WorkspaceRunnerReceipt> StartAsync(TerminalActor actor, WorkspaceDefinition workspace, WorkspaceRunCommand command, CancellationToken token)
        {
            Assert.True(command.RequireControl);
            if (command.UseSharedBudget && !SharedBudgetEnabled)
                throw new WorkspaceRunnerException(WorkspaceRunnerFailure.SharedBudgetRequired);
            if (command.Runtime == "code-server")
            {
                Assert.Null(command.ReportRetentionDays);
                Assert.Equal("/usr/bin/code-server", command.Arguments[0]);
            }
            else if (command.Runtime == "dotnet")
            {
                Assert.True(TrxBundleEnabled);
                Assert.Equal(14, command.ReportRetentionDays);
                Assert.Contains("trx;LogFilePrefix=tests", command.Arguments);
                Assert.Contains("-p:TestTfmsInParallel=false", command.Arguments);
                Assert.Equal(command.UseCoverage, command.Arguments.Contains("XPlat Code Coverage"));
            }
            else if (command.Runtime == "python")
            {
                Assert.Equal(["/usr/local/bin/python3", "-I", "-B", "-m", "pytest"], command.Arguments[..5]);
                Assert.Contains("--junitxml=/tmp/whaledeck-results/tests.xml", command.Arguments);
                Assert.Equal(command.UseCoverage, command.Arguments.Contains("--cov-report=xml:/tmp/whaledeck-results/coverage.cobertura.xml"));
                Assert.Equal(command.CaptureStackFrames, command.Arguments.Contains("--tb=native"));
            }
            else if (command.UseCoverage)
            {
                Assert.Contains("--experimental-test-coverage", command.Arguments);
                Assert.Contains("--test-reporter=lcov", command.Arguments);
                Assert.Equal(command.CaptureStackFrames, command.Arguments.Contains("--test-reporter-destination=stderr"));
            }
            else
            {
                Assert.Equal(14, command.ReportRetentionDays);
                Assert.Equal(["/usr/local/bin/node", "--test", "--test-reporter=junit",
                    "--test-reporter-destination=/tmp/whaledeck-results/tests.xml"], command.Arguments);
            }
            Assert.Equal(workspace.OwnerSubject, actor.Subject);
            Interlocked.Increment(ref _starts);
            throw new WorkspaceRunnerException(WorkspaceRunnerFailure.Retryable);
        }

        public Task<WorkspaceRunnerReceipt> ObserveAsync(TerminalActor actor, WorkspaceDefinition workspace, WorkspaceRunCommand command, CancellationToken token) =>
            ObserveFinished
                ? Task.FromResult(new WorkspaceRunnerReceipt(command.RunId, new string('c', 64), "Failed", 1,
                    Manifest(command), command.CaptureSource ? new(new string('d', 64), true, command.CaptureDependencyLocks
                        ? new([new("前端/pnpm-lock.yaml", new string('e', 64))], false) : null) : null,
                    command.CaptureDiagnostics && !OmitDiagnostics
                        ? new(2_000_000, 1_048_576, 1_048_576, true, ["CS0103"], false, ["PermissionDenied"], 2,
                            ImmutableSortedDictionary<string, long>.Empty.Add("memory.peak:bytes", 123456)
                                .Add("cpu.stat:usage_usec", 50000),
                            command.CaptureDiagnosticLocations ? new([new("src/源码.cs", 21, 4, "CS0103")], false) : null,
                            command.CaptureStackFrames ? new(command.Runtime switch
                            {
                                "dotnet" => [new("src/Case.cs", 10)],
                                "python" => [new("tests/示例 case.py", 17)],
                                _ => [new("src/测试.mjs", 7, 12)]
                            }, false) : null,
                            command.CaptureResourceTimeline ? new([new(0, 0, 40000), new(220, 50000, 90000)], false) : null)
                        : null))
                : throw new WorkspaceRunnerException(InterruptOnObserve ? WorkspaceRunnerFailure.Interrupted : WorkspaceRunnerFailure.NotFound);

        private WorkspaceRunnerArtifact Manifest(WorkspaceRunCommand command)
        {
            var bytes = Artifact(command);
            return new(command.Runtime == "dotnet" ? WorkspaceTestFormat.Trx : WorkspaceTestFormat.JUnit,
                "Present", bytes.Length, Convert.ToHexStringLower(SHA256.HashData(bytes)));
        }

        public Task<WorkspaceRunnerReceipt> ReclaimAsync(TerminalActor actor, WorkspaceDefinition workspace, WorkspaceRunCommand command, CancellationToken token)
        {
            Reclaims++;
            return Task.FromResult(new WorkspaceRunnerReceipt(command.RunId, new string('a', 64), "Interrupted", null));
        }

        public Task<WorkspaceRunnerReceipt> CancelAsync(TerminalActor actor, WorkspaceDefinition workspace, WorkspaceRunCommand command, CancellationToken token)
        {
            Cancels++;
            if (LoseCancelReply)
            {
                LoseCancelReply = false;
                throw new WorkspaceRunnerException(WorkspaceRunnerFailure.Retryable);
            }
            return Task.FromResult(new WorkspaceRunnerReceipt(command.RunId, new string('b', 64), "Cancelled", null));
        }

        public Task<byte[]> ReadTestArtifactAsync(TerminalActor actor, WorkspaceDefinition workspace, WorkspaceRunCommand command,
            WorkspaceRunnerReceipt receipt, CancellationToken token)
        {
            ArtifactReads++;
            return Task.FromResult(CorruptArtifact ? new byte[] { 0x41 } : Artifact(command));
        }

        public async Task RetireTestArtifactAsync(TerminalActor actor, WorkspaceDefinition workspace, WorkspaceRunCommand command,
            WorkspaceRunnerReceipt receipt, CancellationToken token)
        {
            if (RetireProbe is not null) await RetireProbe(command.RunId);
            RetireCalls++;
            if (RetireEffects == 0) RetireEffects++;
            if (!LoseRetirementReply) return;
            LoseRetirementReply = false;
            throw new WorkspaceRunnerException(WorkspaceRunnerFailure.Retryable);
        }

        private byte[] Artifact(WorkspaceRunCommand command)
        {
            var dotnet = command.Runtime == "dotnet";
            var tests = dotnet ? _trxBundle : _artifact;
            if (!command.UseCoverage) return tests;

            const string cobertura = """
                <coverage lines-covered="1" lines-valid="1" branches-covered="1" branches-valid="2">
                  <packages><package name="fixture"><classes><class filename="coverage-fixture-private" name="Fixture">
                    <lines><line number="1" hits="1" branch="True" condition-coverage="50% (1/2)"/></lines>
                  </class></classes></package></packages>
                </coverage>
                """;
            const string lcov = """
                TN:
                SF:coverage-fixture-private
                DA:1,1
                LF:1
                LH:1
                BRDA:1,0,0,1
                BRDA:1,0,1,0
                BRF:2
                BRH:1
                end_of_record
                """;
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
            writer.Write("WDTEST\u0001"u8);
            writer.Write((byte)0);
            writer.Write(tests.Length);
            writer.Write(tests);
            writer.Write((byte)0);
            writer.Write(dotnet ? (byte)2 : (byte)1);
            var member = Encoding.UTF8.GetBytes(command.Runtime == "node" ? lcov : cobertura);
            for (var index = 0; index < (dotnet ? 2 : 1); index++)
            {
                writer.Write(member.Length);
                writer.Write(member);
            }
            writer.Flush();
            return stream.ToArray();
        }

        private static byte[] TrxBundle()
        {
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
            writer.Write("WDTRX\u0001"u8);
            writer.Write(2);
            foreach (var (id, state, passed, failed) in new[]
            {
                ("539dc038-d289-435c-9342-c0f7f9ff10fd", "Passed", 1, 0),
                ("ee03c873-61a7-4857-9edc-ce2ad314a818", "Failed", 0, 1)
            })
            {
                var member = Encoding.UTF8.GetBytes($"""
                    <TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010">
                      <Results><UnitTestResult executionId="{id}" outcome="{state}" testName="bundle-fixture-private"/></Results>
                      <ResultSummary outcome="Completed"><Counters total="1" passed="{passed}" failed="{failed}"/></ResultSummary>
                    </TestRun>
                    """);
                writer.Write(member.Length);
                writer.Write(member);
            }
            writer.Flush();
            return stream.ToArray();
        }
    }
}
