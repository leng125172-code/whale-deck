using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using WhaleDeck.Application.Development;
using WhaleDeck.Application.Models;
using WhaleDeck.Domain.Entities;

namespace WhaleDeck.Infrastructure.Persistence;

public sealed class WorkspaceRunRepository(PlatformDbContext db, TimeProvider clock, WorkspaceRegistrationPolicy policy)
    : IWorkspaceRunStore, IWorkspaceRunReportWork
{
    private const int ActivityPageSize = 32;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private sealed record Snapshot(WorkspaceDefinition Workspace, WorkspaceRunCommand Command);

    public Task<WorkspaceRunView> EnqueueAsync(WorkspaceDefinition workspace, TerminalActor actor, Guid key,
        WorkspaceRunInput input, CancellationToken token, bool useSharedBudget = false, WorkspaceDesktopTestSession? desktop = null,
        bool useTrxBundle = false, bool useCoverage = false, bool captureSource = false, bool captureDiagnostics = false,
        bool captureDiagnosticLocations = false, bool captureStackFrames = false, bool captureDependencyLocks = false,
        bool captureResourceTimeline = false, bool captureOutput = false) =>
        db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
    {
        db.ChangeTracker.Clear();
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        await db.Database.ExecuteSqlRawAsync("SET LOCAL lock_timeout='3s'", token);
        var idempotency = key.ToString("D");
        var request = JsonSerializer.Serialize(new { workspaceId = workspace.Id, version = workspace.Version,
            environmentSha256 = workspace.EnvironmentSha256, input.Runtime, input.Task }, Json);
        var prior = desktop is null ? await ReplayAsync(actor.Subject, idempotency, request, token) : null;
        if (prior is not null) return prior;
        try { await WorkspaceMutationFence.RequireActiveAsync(db, workspace.Id, actor.Subject, token, workspace); }
        catch (InvalidOperationException) when (desktop is null)
        {
            // A concurrent winner may have committed just before stop took the
            // workspace fence. Exact replay remains a read, never new execution.
            var winner = await ReplayAsync(actor.Subject, idempotency, request, token);
            if (winner is not null) return winner;
            throw;
        }
        if (desktop is not null)
        {
            if (input.Task != "test") throw new ArgumentException("WORKSPACE_TEST_REQUEST_INVALID");
            await WorkspaceSessionRepository.RequireDesktopTestLeaseAsync(db, actor, workspace, desktop, clock, token);
            prior = await ReplayAsync(actor.Subject, idempotency, request, token);
            if (prior is not null) return prior;
            if (!useSharedBudget) throw new InvalidOperationException("WORKSPACE_RUN_AGENT_SHARED_BUDGET_REQUIRED");
        }
        var features = new WorkspaceRunnerFeatures(useSharedBudget, useTrxBundle, useCoverage, captureSource,
            captureDiagnostics, captureDiagnosticLocations, captureStackFrames, captureDependencyLocks,
            ResourceTimeline: captureResourceTimeline, LiveOutput: captureOutput);
        var (row, job) = await StageRunAsync(db, policy, workspace, actor, input, features, idempotency, request, clock.GetUtcNow(), token);
        try
        {
            await db.SaveChangesAsync(token);
            await transaction.CommitAsync(token);
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation } postgres)
        {
            await transaction.RollbackAsync(token);
            db.ChangeTracker.Clear();
            var winner = await ReplayAsync(actor.Subject, idempotency, request, token);
            if (winner is not null) return winner;
            if (IsPendingSlotIndex(postgres.ConstraintName))
                throw new InvalidOperationException("WORKSPACE_RUN_ALREADY_PENDING");
            throw;
        }
        return View(row, job);
    });

    internal static async Task<(WorkspaceRunIntent Row, OperationJob Job)> StageRunAsync(PlatformDbContext db,
        WorkspaceRegistrationPolicy policy, WorkspaceDefinition workspace, TerminalActor actor, WorkspaceRunInput input,
        WorkspaceRunnerFeatures features, string idempotency, string request, DateTimeOffset now, CancellationToken token,
        int parallelSlot = 0)
    {
        var sourceBaseline = features.Source
            ? await WorkspaceSourceRepository.PublishedHeads(db, workspace.Id, actor.Subject)
                .Select(source => new WorkspaceRunSourceBaseline(source.ContentSha256!, source.GitCommit))
                .SingleOrDefaultAsync(token)
            : null;
        var job = new OperationJob
        {
            ActorSubject = actor.Subject, JobType = WorkspaceRuns.JobType, ResourceId = workspace.Id,
            RequestJson = request, IdempotencyKey = idempotency, CreatedAtUtc = now
        };
        var row = new WorkspaceRunIntent
        {
            Id = job.Id, WorkspaceId = workspace.Id, Runtime = input.Runtime, Task = input.Task,
            UseSharedBudget = features.SharedBudget, ParallelSlot = parallelSlot,
            SnapshotJson = JsonSerializer.Serialize(new Snapshot(workspace,
                WorkspaceRuns.BindCommand(job.Id, workspace, input, policy.ReportRetentionDays,
                    features.SharedBudget, features.TrxBundle, features.Coverage, features.Source, sourceBaseline,
                    features.Diagnostics, features.DiagnosticLocations, features.StackFrames, features.DependencyLocks, features.ResourceTimeline,
                    parallelSlot, features.LiveOutput)), Json),
            LoginBinding = actor.LoginBinding, AvailableAtUtc = now
        };
        db.OperationJobs.Add(job);
        db.WorkspaceRunIntents.Add(row);
        Event(db, job, "WORKSPACE_RUN_QUEUED", now);
        Audit(db, actor, row, "development.workspace.run.enqueue", "Accepted", now);
        return (row, job);
    }

    internal static bool IsPendingSlotIndex(string? name) =>
        name is "uq_workspace_run_pending_ide" or "uq_workspace_run_pending_task" or "uq_workspace_run_pending_branch2";

    private async Task<WorkspaceRunView?> ReplayAsync(string subject, string key, string request, CancellationToken token)
    {
        var job = await db.OperationJobs.AsNoTracking()
            .SingleOrDefaultAsync(row => row.ActorSubject == subject && row.IdempotencyKey == key, token);
        if (job is null) return null;
        if (job.JobType != WorkspaceRuns.JobType || !JobRepository.JsonRequestsEqual(job.RequestJson, request))
            throw new InvalidOperationException("WORKSPACE_RUN_KEY_CONFLICT");
        var intent = await db.WorkspaceRunIntents.AsNoTracking().SingleAsync(row => row.Id == job.Id, token);
        return View(intent, job);
    }

    public Task<WorkspaceRunView?> ReplayAsync(WorkspaceDefinition workspace, TerminalActor actor, Guid key,
        WorkspaceRunInput input, CancellationToken token) => ReplayAsync(actor.Subject, key.ToString("D"),
            JsonSerializer.Serialize(new { workspaceId = workspace.Id, version = workspace.Version,
                environmentSha256 = workspace.EnvironmentSha256, input.Runtime, input.Task }, Json), token);

    public async Task<WorkspaceRunView?> GetAsync(Guid workspaceId, Guid runId, string owner, CancellationToken token,
        long? afterEvent = null)
    {
        var pair = await (from row in db.WorkspaceRunIntents.AsNoTracking()
                          join job in db.OperationJobs.AsNoTracking() on row.Id equals job.Id
                          where row.WorkspaceId == workspaceId && row.Id == runId && job.ResourceId == workspaceId &&
                                job.ActorSubject == owner && job.JobType == WorkspaceRuns.JobType
                          select new { row, job }).SingleOrDefaultAsync(token);
        if (pair is null) return null;
        var view = View(pair.row, pair.job);
        if (afterEvent is not { } cursor) return view;

        // State and events use the same committed version even if a Worker
        // advances the run between the two queries.
        var through = pair.job.Version + 1;
        var events = await db.OperationJobEvents.AsNoTracking()
            .Where(item => item.JobId == runId && item.Sequence > cursor && item.Sequence <= through)
            .OrderBy(item => item.Sequence)
            .Select(item => new { item.Sequence, item.MessageCode, item.State, item.Phase, item.OccurredAtUtc })
            .Take(ActivityPageSize + 1).ToArrayAsync(token);
        var milestones = events.Take(ActivityPageSize).Select(item =>
            ActivityKind(item.MessageCode, item.State, item.Phase) is { } kind
                ? new WorkspaceRunMilestone(item.Sequence, kind, item.OccurredAtUtc)
                : null).OfType<WorkspaceRunMilestone>().ToArray();
        var nextAfter = events.Length > ActivityPageSize ? (long?)events[ActivityPageSize - 1].Sequence : null;
        var isSettled = pair.row.FinishedAtUtc is not null && pair.row.ReportStage is not ("Collect" or "Retire");
        return view with { Activity = new(milestones, nextAfter, isSettled) };
    }

    private static string? ActivityKind(string code, string state, string phase) => (code, state, phase) switch
    {
        ("WORKSPACE_RUN_QUEUED", "Queued", "Queued") => "Queued",
        ("WORKSPACE_RUN_DISPATCH_COMMITTED", "Running", "DispatchCommitted") => "DispatchCommitted",
        ("WORKSPACE_RUN_CANCEL_REQUESTED", "Running", _) => "CancellationRequested",
        ("WORKSPACE_RUN_CANCEL_REQUESTED" or "WORKSPACE_RUN_ADMISSION_ENDED", "Canceled", "CanceledBeforeDispatch") => "CanceledBeforeDispatch",
        ("WORKSPACE_RUN_SETTLED", "Canceled", "CanceledAtHost") => "CanceledAtHost",
        ("WORKSPACE_RUN_SETTLED", "Succeeded", "Completed") => "Succeeded",
        ("WORKSPACE_RUN_TASK_FAILED", "Failed", "TaskFailed") => "TaskFailed",
        ("WORKSPACE_RUN_TIMED_OUT", "Failed", "TimedOut") => "TimedOut",
        ("WORKSPACE_RUN_INTERRUPTED", "Failed", "Interrupted") => "Interrupted",
        ("WORKSPACE_RUN_DEPENDENCY_FAILED", "Failed", "DependencyFailed") => "DependencyFailed",
        ("WORKSPACE_RUN_RESULT_UNKNOWN", "Failed", "ResultUnknown") => "ResultUnknown",
        ("WORKSPACE_RUN_AGENT_RESTORE_REQUIRED" or "WORKSPACE_RUN_AGENT_SHARED_BUDGET_REQUIRED" or
         "WORKSPACE_RUN_AGENT_IDE_REQUIRED" or "WORKSPACE_RUN_AGENT_REPORT_TRANSFER_REQUIRED" or
         "WORKSPACE_RUN_AGENT_CONTROL_REQUIRED", "Failed", "AgentUnavailable") => "AgentUnavailable",
        ("WORKSPACE_RUN_REPORT_STORED", "Succeeded" or "Failed" or "Canceled", _) => "ReportStored",
        ("WORKSPACE_RUN_REPORT_STORED_ATTENTION", "Succeeded" or "Failed" or "Canceled", _) => "ReportStoredAttention",
        ("WORKSPACE_RUN_REPORT_ARTIFACT_RETIRED", "Succeeded" or "Failed" or "Canceled", _) => "ReportArtifactRetired",
        ("WORKSPACE_RUN_REPORT_ATTENTION", "Succeeded" or "Failed" or "Canceled", _) => "ReportAttention",
        _ => null
    };

    public async Task<WorkspaceRunResourceTarget?> GetResourceTargetAsync(Guid workspaceId, Guid runId, string owner, CancellationToken token)
    {
        var pair = await (from row in db.WorkspaceRunIntents.AsNoTracking()
                          join job in db.OperationJobs.AsNoTracking() on row.Id equals job.Id
                          where row.WorkspaceId == workspaceId && row.Id == runId && job.ResourceId == workspaceId &&
                                job.ActorSubject == owner && job.JobType == WorkspaceRuns.JobType
                          select new { row, job }).SingleOrDefaultAsync(token);
        if (pair is null) return null;
        var (workspace, command) = SnapshotOf(pair.row);
        if (workspace.Id != workspaceId || workspace.OwnerSubject != owner || command.RunId != runId ||
            command.Runtime != pair.row.Runtime || command.UseSharedBudget != pair.row.UseSharedBudget ||
            command.ParallelSlot != pair.row.ParallelSlot)
            throw new InvalidDataException("WORKSPACE_RUN_SNAPSHOT_INVALID");
        return new(View(pair.row, pair.job), workspace, command);
    }

    public async Task<WorkspaceRunPage> ListAsync(Guid workspaceId, string owner, Guid? after, int take,
        CancellationToken token, bool testsOnly = false, bool activeOnly = false)
    {
        var jobs = db.OperationJobs.AsNoTracking()
            .Where(job => job.ResourceId == workspaceId && job.ActorSubject == owner && job.JobType == WorkspaceRuns.JobType);
        var runs = db.WorkspaceRunIntents.AsNoTracking()
            .Where(run => run.WorkspaceId == workspaceId && (!testsOnly || run.Task == "test") &&
                (!activeOnly || run.FinishedAtUtc == null));
        if (after is { } id)
        {
            var cursor = await (from job in jobs
                                join row in runs on job.Id equals row.Id
                                where job.Id == id
                                select new { job.Id, job.CreatedAtUtc }).SingleOrDefaultAsync(token)
                ?? throw new KeyNotFoundException("WORKSPACE_RUN_CURSOR_NOT_FOUND");
            jobs = db.OperationJobs.FromSqlInterpolated($"""
                SELECT * FROM operation_jobs
                WHERE resource_id = {workspaceId} AND actor_subject = {owner} AND job_type = {WorkspaceRuns.JobType}
                  AND (created_at_utc, id) < ({cursor.CreatedAtUtc}, {cursor.Id})
                """).AsNoTracking();
        }
        var items = await (from job in jobs
                           join row in runs on job.Id equals row.Id
                           where !activeOnly || job.CancelRequestedAtUtc == null
                           orderby job.CreatedAtUtc descending, job.Id descending
                           select new { row, job }).Take(take + 1).ToArrayAsync(token);
        return new([.. items.Take(take).Select(item => View(item.row, item.job))],
            items.Length > take ? items[take - 1].job.Id : null);
    }

    public Task<WorkspaceRunView> CancelAsync(Guid workspaceId, Guid runId, TerminalActor actor, CancellationToken token) =>
        ChangeAsync(runId, (row, job) => CancelOwnedRun(workspaceId, actor, row, job), token);

    public Task<WorkspaceRunView> CancelDesktopTestAsync(WorkspaceDefinition workspace, Guid runId, TerminalActor actor,
        WorkspaceDesktopTestSession desktop, CancellationToken token) =>
        ChangeAsync(runId, (row, job) => CancelOwnedRun(workspace.Id, actor, row, job, testsOnly: true), token, async () =>
        {
            await WorkspaceMutationFence.RequireActiveAsync(db, workspace.Id, actor.Subject, token, workspace);
            await WorkspaceSessionRepository.RequireDesktopTestLeaseAsync(db, actor, workspace, desktop, clock, token);
            if (!await db.WorkspaceRunIntents.AnyAsync(row => row.Id == runId && row.WorkspaceId == workspace.Id &&
                    row.Task == "test", token)) throw NotFound();
        });

    private WorkspaceRunView CancelOwnedRun(Guid workspaceId, TerminalActor actor, WorkspaceRunIntent row, OperationJob job,
        bool testsOnly = false)
    {
        if (row.WorkspaceId != workspaceId || job.ActorSubject != actor.Subject || (testsOnly && row.Task != "test")) throw NotFound();
        RequestCancellation(db, row, job, actor, clock.GetUtcNow());
        return View(row, job);
    }

    internal static async Task CancelIdeForStopAsync(PlatformDbContext db, WorkspaceDefinition workspace, Guid runId,
        TerminalActor actor, DateTimeOffset now, CancellationToken token)
    {
        // The lifecycle transaction holds the workspace mutation fence. The
        // same intent lock serializes cancellation with the dispatch commit.
        var row = (await db.WorkspaceRunIntents.FromSqlInterpolated($"""
            SELECT * FROM development_workspace_runs WHERE id = {runId} AND workspace_id = {workspace.Id} FOR UPDATE
            """).ToArrayAsync(token)).SingleOrDefault();
        var job = await db.OperationJobs.SingleOrDefaultAsync(item => item.Id == runId && item.JobType == WorkspaceRuns.JobType &&
            item.ResourceId == workspace.Id && item.ActorSubject == workspace.OwnerSubject, token);
        if (row is not { Runtime: "code-server", Task: "ide" } || job is null)
            throw new InvalidOperationException("WORKSPACE_LIFECYCLE_PLAN_CHANGED");
        RequestCancellation(db, row, job, actor, now);
    }

    internal static void RequestCancellation(PlatformDbContext db, WorkspaceRunIntent row, OperationJob job,
        TerminalActor actor, DateTimeOffset now)
    {
        if (row.FinishedAtUtc is not null || job.CancelRequestedAtUtc is not null) return;
        job.CancelRequestedAtUtc = now;
        job.Version++;
        if (job.StartedAtUtc is null)
        {
            job.State = "Canceled";
            job.Phase = "CanceledBeforeDispatch";
            job.CompletedAtUtc = row.FinishedAtUtc = now;
            row.Lease = null;
            row.LeaseUntilUtc = null;
            QueueReport(row, SnapshotOf(row).Command, now);
        }
        else row.AvailableAtUtc = now;
        Event(db, job, "WORKSPACE_RUN_CANCEL_REQUESTED", now);
        Audit(db, actor, row, "development.workspace.run.cancel", "Accepted", now);
    }

    public async Task<WorkspaceRunClaim?> ClaimAsync(CancellationToken token) =>
        (await ClaimCoreAsync(report: false, token))?.Execution;

    public Task<WorkspaceRunReportClaim?> ClaimReportAsync(CancellationToken token) => ClaimCoreAsync(report: true, token);

    private Task<WorkspaceRunReportClaim?> ClaimCoreAsync(bool report, CancellationToken token) =>
        db.Database.CreateExecutionStrategy().ExecuteAsync<WorkspaceRunReportClaim?>(async () =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(token);
            var now = clock.GetUtcNow();
            var rows = await db.WorkspaceRunIntents.FromSqlInterpolated($"""
                SELECT * FROM development_workspace_runs
                 WHERE (CASE WHEN {report} THEN report_stage IN ('Collect', 'Retire') ELSE finished_at_utc IS NULL END)
                   AND available_at_utc <= {now}
                   AND (lease_until_utc IS NULL OR lease_until_utc <= {now})
                 ORDER BY available_at_utc, id
                 LIMIT 1 FOR UPDATE SKIP LOCKED
                """).ToListAsync(token);
            if (rows.Count == 0) return null;
            var row = rows[0];
            var job = await db.OperationJobs.SingleAsync(item => item.Id == row.Id && item.JobType == WorkspaceRuns.JobType, token);
            var lease = Guid.NewGuid();
            row.Lease = lease;
            row.LeaseUntilUtc = now.AddSeconds(40);
            var snapshot = SnapshotOf(row);
            var (workspace, command) = snapshot;
            if (workspace.Id != row.WorkspaceId || workspace.OwnerSubject != job.ActorSubject || job.ResourceId != row.WorkspaceId ||
                command.RunId != job.Id || command.Runtime != row.Runtime || !command.RequireControl ||
                command.UseSharedBudget != row.UseSharedBudget || command.ParallelSlot != row.ParallelSlot ||
                command.CpuMillis != workspace.Budget.CpuMillis || command.MemoryMiB != workspace.Budget.MemoryMiB ||
                command.DeadlineSeconds is < 1 or > 3600 || command.ReportRetentionDays is < 1 or > 365 ||
                (report && command.ReportRetentionDays is null))
                throw new InvalidDataException("WORKSPACE_RUN_SNAPSHOT_INVALID");
            await db.SaveChangesAsync(token);
            await transaction.CommitAsync(token);
            return new(new(View(row, job), workspace, new(job.ActorSubject, null, [], row.LoginBinding, job.Id.ToString("N"), null),
                lease, command, job.StartedAtUtc), row.ReportStage ?? "", report ? Receipt(job) : null);
        });

    public Task<bool> EnterDispatchAsync(WorkspaceRunClaim claim, CancellationToken token) =>
        ChangeAsync(claim.Run.RunId, (row, job) =>
        {
            var now = clock.GetUtcNow();
            if (!Owns(row, claim, now) || job.StartedAtUtc is not null || job.CancelRequestedAtUtc is not null) return false;
            job.StartedAtUtc = now;
            job.State = "Running";
            job.Phase = "DispatchCommitted";
            job.Version++;
            Event(db, job, "WORKSPACE_RUN_DISPATCH_COMMITTED", now);
            return true;
        }, token);

    public Task DeferAsync(WorkspaceRunClaim claim, CancellationToken token) => ChangeAsync(claim.Run.RunId, (row, _) =>
    {
        var now = clock.GetUtcNow();
        if (!Owns(row, claim, now)) return false;
        row.AvailableAtUtc = now.AddSeconds(4);
        row.Lease = null;
        row.LeaseUntilUtc = null;
        return true;
    }, token);

    public Task FinishAsync(WorkspaceRunClaim claim, string state, string phase, string? errorCode, WorkspaceRunnerReceipt? receipt,
        CancellationToken token) => ChangeAsync(claim.Run.RunId, (row, job) =>
    {
        var now = clock.GetUtcNow();
        if (!Owns(row, claim, now)) return false;
        job.State = state;
        job.Phase = phase;
        job.ErrorCode = errorCode;
        job.ResultJson = receipt is null ? null : JsonSerializer.Serialize(receipt, Json);
        job.CompletedAtUtc = row.FinishedAtUtc = now;
        job.Version++;
        row.Lease = null;
        row.LeaseUntilUtc = null;
        QueueReport(row, claim.Command, now);
        Event(db, job, errorCode ?? "WORKSPACE_RUN_SETTLED", now);
        Audit(db, claim.Actor, row, "development.workspace.run.settle", state, now);
        return true;
    }, token);

    public Task ReleaseReportAsync(WorkspaceRunReportClaim claim, string? terminalStage, CancellationToken token) =>
        ChangeAsync(claim.Execution.Run.RunId, (row, job) =>
        {
            var now = clock.GetUtcNow();
            if (row.ReportStage != claim.Stage || row.Lease != claim.Execution.Lease ||
                row.LeaseUntilUtc is not { } deadline || deadline <= now) return false;
            if (terminalStage is not null)
            {
                if ((claim.Stage, terminalStage) is not (("Retire", "Complete") or ("Retire", "Attention") or ("Collect", "Attention")))
                    throw new ArgumentException("WORKSPACE_REPORT_STAGE_INVALID");
                row.ReportStage = terminalStage;
                RecordReportEvent(db, job, terminalStage == "Complete" ? "WORKSPACE_RUN_REPORT_ARTIFACT_RETIRED" :
                    "WORKSPACE_RUN_REPORT_ATTENTION", now);
                Audit(db, claim.Execution.Actor, row, claim.Stage == "Retire" ? "development.workspace.report.retire" :
                    "development.workspace.report.collect", terminalStage, now);
            }
            else row.AvailableAtUtc = now.AddSeconds(15);
            row.Lease = null;
            row.LeaseUntilUtc = null;
            return true;
        }, token);

    private static void QueueReport(WorkspaceRunIntent row, WorkspaceRunCommand command, DateTimeOffset now)
    {
        if (command.ReportRetentionDays is null) return;
        row.ReportStage = "Collect";
        row.AvailableAtUtc = now;
    }

    private static Snapshot SnapshotOf(WorkspaceRunIntent row) => JsonSerializer.Deserialize<Snapshot>(row.SnapshotJson, Json)
        ?? throw new InvalidDataException("WORKSPACE_RUN_SNAPSHOT_INVALID");

    private static WorkspaceRunnerReceipt? Receipt(OperationJob job) =>
        job.ResultJson is null ? null : JsonSerializer.Deserialize<WorkspaceRunnerReceipt>(job.ResultJson, Json);

    private Task<T> ChangeAsync<T>(Guid id, Func<WorkspaceRunIntent, OperationJob, T> change, CancellationToken token,
        Func<Task>? authorize = null) =>
        db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(token);
            await db.Database.ExecuteSqlRawAsync("SET LOCAL lock_timeout='3s'", token);
            if (authorize is not null) await authorize();
            var rows = await db.WorkspaceRunIntents.FromSqlInterpolated(
                $"SELECT * FROM development_workspace_runs WHERE id = {id} FOR UPDATE").ToListAsync(token);
            var row = rows.SingleOrDefault() ?? throw NotFound();
            var job = await db.OperationJobs.SingleAsync(item => item.Id == row.Id && item.JobType == WorkspaceRuns.JobType, token);
            var result = change(row, job);
            await db.SaveChangesAsync(token);
            await transaction.CommitAsync(token);
            return result;
        });

    private static bool Owns(WorkspaceRunIntent row, WorkspaceRunClaim claim, DateTimeOffset now) =>
        row.FinishedAtUtc is null && row.Lease == claim.Lease && row.LeaseUntilUtc > now;

    private static void Event(PlatformDbContext db, OperationJob job, string code, DateTimeOffset now) => db.OperationJobEvents.Add(new()
    {
        JobId = job.Id, Sequence = job.Version + 1, State = job.State, Phase = job.Phase, MessageCode = code, OccurredAtUtc = now
    });

    internal static void RecordReportEvent(PlatformDbContext db, OperationJob job, string code, DateTimeOffset now)
    {
        job.Version++;
        Event(db, job, code, now);
    }

    private static void Audit(PlatformDbContext db, TerminalActor actor, WorkspaceRunIntent row, string action, string result, DateTimeOffset now) =>
        db.AuditEvents.Add(new()
        {
            ActorSubject = actor.Subject, Action = action, TargetType = "workspace", TargetId = row.WorkspaceId.ToString("D"),
            Result = result, JobId = row.Id, TraceId = actor.TraceId, SourceIp = actor.SourceIp, OccurredAtUtc = now
        });

    private WorkspaceRunView View(WorkspaceRunIntent row, OperationJob job)
    {
        var receipt = Receipt(job);
        return new(row.Id, row.WorkspaceId, row.Runtime, row.Task, job.State, job.Phase, job.CreatedAtUtc, job.CompletedAtUtc,
            job.CancelRequestedAtUtc is not null, job.ErrorCode, receipt?.Status, row.ReportStage switch
        {
            not null when job.CompletedAtUtc is { } completed && SnapshotOf(row).Command.ReportRetentionDays is { } days &&
                completed.AddDays(days) <= clock.GetUtcNow() => "Expired",
            "Collect" => "Pending",
            "Retire" or "Complete" => "Available",
            "Attention" => "ArtifactAttention",
            _ => null
        }, receipt?.RuntimeExitCode);
    }

    private static KeyNotFoundException NotFound() => new("WORKSPACE_RUN_NOT_FOUND");
}
