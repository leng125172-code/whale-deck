using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using WhaleDeck.Application.Development;
using WhaleDeck.Application.Models;
using WhaleDeck.Domain.Entities;

namespace WhaleDeck.Infrastructure.Persistence;

public sealed class WorkspaceRestoreRepository(PlatformDbContext db, TimeProvider clock,
    IWorkspaceLifecycleStore lifecycle, IWorkspaceArchiveStore archives) : IWorkspaceRestoreStore
{
    public const string JobType = "development.workspace.restore";

    public Task<WorkspaceRestoreView> BeginAsync(TerminalActor actor, WorkspaceDefinition workspace, Guid archiveId,
        Guid key, CancellationToken token) => TransactionAsync(async () =>
    {
        if (key == Guid.Empty || archiveId == Guid.Empty) throw new ArgumentException("WORKSPACE_RESTORE_INVALID");
        var current = await LockAsync(workspace.Id, token);
        var request = JsonSerializer.Serialize(new { workspaceId = workspace.Id, archiveId, expectedEpoch = workspace.LifecycleVersion });
        var replay = await db.OperationJobs.AsNoTracking().SingleOrDefaultAsync(job =>
            job.ActorSubject == actor.Subject && job.IdempotencyKey == key.ToString("D"), token);
        if (replay is not null)
        {
            if (replay.JobType != JobType || replay.ResourceId != workspace.Id || !JobRepository.JsonRequestsEqual(replay.RequestJson, request))
                throw new InvalidOperationException("WORKSPACE_RESTORE_KEY_CONFLICT");
            return View(await db.WorkspaceRestoreIntents.AsNoTracking().SingleAsync(row => row.Id == replay.Id && row.WorkspaceId == workspace.Id && row.ArchiveId == archiveId, token), replay);
        }
        if (current.Version != workspace.Version || current.LifecycleVersion != workspace.LifecycleVersion ||
            current.OwnerSubject != workspace.OwnerSubject || current.StorageRootId != workspace.StorageRootId ||
            current.EnvironmentSha256 != workspace.EnvironmentSha256 || current.Budget != workspace.Budget)
            throw new InvalidOperationException("WORKSPACE_RESTORE_STATE_CHANGED");
        await lifecycle.RequireIdleAsync(workspace.Id, token);
        if (await db.WorkspaceLifecycleIntents.AnyAsync(row => row.WorkspaceId == workspace.Id && row.FinishedAtUtc == null, token) ||
            await db.WorkspaceRetirementIntents.AnyAsync(row => row.WorkspaceId == workspace.Id && row.FinishedAtUtc == null, token) ||
            await db.WorkspaceRetirementWorkflows.AnyAsync(row => row.WorkspaceId == workspace.Id && row.FinishedAtUtc == null, token))
            throw new InvalidOperationException("WORKSPACE_RESTORE_NOT_IDLE");
        var verification = await archives.VerifiedTaskAsync(current, archiveId, token);
        var now = clock.GetUtcNow();
        var job = new OperationJob { JobType = JobType, ActorSubject = actor.Subject, ResourceId = workspace.Id,
            IdempotencyKey = key.ToString("D"), RequestJson = request, CreatedAtUtc = now, Phase = "Submit" };
        var row = new WorkspaceRestoreIntent { Id = job.Id, WorkspaceId = workspace.Id, ArchiveId = archiveId,
            VerificationId = verification.TaskId, ExecutionSubject = actor.Subject, LoginBinding = actor.LoginBinding, AvailableAtUtc = now };
        db.OperationJobs.Add(job);
        db.WorkspaceRestoreIntents.Add(row);
        Event(job, actor, "request", now);
        return View(row, job);
    }, token);

    public async Task<WorkspaceRestoreView?> FindAsync(Guid workspaceId, Guid archiveId, Guid? taskId, CancellationToken token)
    {
        var match = await (from row in db.WorkspaceRestoreIntents.AsNoTracking()
                           join job in db.OperationJobs.AsNoTracking() on row.Id equals job.Id
                           where row.WorkspaceId == workspaceId && row.ArchiveId == archiveId &&
                                 job.JobType == JobType && job.ResourceId == workspaceId &&
                                 (taskId == null || row.Id == taskId)
                           orderby row.FinishedAtUtc == null descending, job.CreatedAtUtc descending, row.Id descending
                           select new { Row = row, Job = job }).FirstOrDefaultAsync(token);
        return match == null ? null : View(match.Row, match.Job);
    }

    public Task<WorkspaceRestoreView> ControlAsync(TerminalActor actor, WorkspaceDefinition workspace, Guid archiveId,
        Guid taskId, WorkspaceRestoreControl control, CancellationToken token) => TransactionAsync(async () =>
    {
        var current = await LockAsync(workspace.Id, token);
        var row = await IntentAsync(workspace.Id, taskId, token);
        if (row.ArchiveId != archiveId) throw new KeyNotFoundException("WORKSPACE_RESTORE_NOT_FOUND");
        if (!control.Confirmed || current.Version != workspace.Version || current.OwnerSubject != workspace.OwnerSubject ||
            current.StorageRootId != workspace.StorageRootId || current.LifecycleVersion != workspace.LifecycleVersion ||
            row.FinishedAtUtc != null || row.Lease != null || control.RequestSha256 != row.RequestSha256 ||
            (await archives.VerifiedTaskAsync(current, archiveId, token)).TaskId != row.VerificationId)
            throw new InvalidOperationException("WORKSPACE_RESTORE_STATE_CHANGED");
        var job = await JobAsync(row, token);
        if (job.Version != control.ExpectedVersion) throw new InvalidOperationException("WORKSPACE_RESTORE_STATE_CHANGED");
        row.Phase = job.Phase = (control.Action, row.Phase, row.AuthorizationRequired) switch
        {
            ("authorize", _, true) => row.Phase,
            ("recover", "Interrupted", false) => "Recover",
            ("cancel", "Interrupted", false) => "Cancel",
            ("cleanup", "Succeeded", false) => "Cleanup",
            _ => throw new InvalidOperationException("WORKSPACE_RESTORE_PHASE_CHANGED")
        };
        row.AuthorizationRequired = false;
        row.ExecutionSubject = actor.Subject;
        row.LoginBinding = actor.LoginBinding;
        row.AvailableAtUtc = clock.GetUtcNow();
        job.Version++;
        job.ErrorCode = null;
        Event(job, actor, control.Action, row.AvailableAtUtc);
        return View(row, job);
    }, token);

    public Task<WorkspaceRestoreLease?> ClaimAsync(CancellationToken token) => TransactionAsync<WorkspaceRestoreLease?>(async () =>
    {
        var now = clock.GetUtcNow();
        var selected = await db.WorkspaceRestoreIntents.AsNoTracking().Where(row => row.FinishedAtUtc == null &&
            !row.AuthorizationRequired && row.Phase != "Interrupted" && row.Phase != "Succeeded" &&
            row.AvailableAtUtc <= now && (row.LeaseUntilUtc == null || row.LeaseUntilUtc <= now))
            .OrderBy(row => row.AvailableAtUtc).ThenBy(row => row.Id).FirstOrDefaultAsync(token);
        if (selected is null) return null;
        var workspace = await LockAsync(selected.WorkspaceId, token);
        var row = await IntentAsync(selected.WorkspaceId, selected.Id, token);
        if (row.AuthorizationRequired || row.Phase != selected.Phase || row.LeaseUntilUtc > now ||
            row.FinishedAtUtc != null || row.AvailableAtUtc > now) return null;
        var verification = await archives.VerifiedTaskAsync(workspace, row.ArchiveId, token);
        if (verification.TaskId != row.VerificationId)
            throw new InvalidOperationException("WORKSPACE_RESTORE_VERIFICATION_CHANGED");
        var job = await JobAsync(row, token);
        var action = Enum.Parse<WorkspaceRestoreAction>(row.Phase);
        var lease = Guid.NewGuid();
        row.Lease = lease;
        row.LeaseUntilUtc = now.AddSeconds(90);
        job.StartedAtUtc ??= now;
        job.State = "Running";
        return new(lease, new(new(row.ExecutionSubject, null, [], row.LoginBinding, lease.ToString("N"), null), workspace,
            new(row.Id, verification, row.RequestSha256 ?? ""), row.SubmissionSha256 ?? "", action));
    }, token);

    public async Task<bool> RenewAsync(WorkspaceRestoreLease lease, CancellationToken token)
    {
        var now = clock.GetUtcNow();
        var claim = lease.Claim;
        var phase = claim.Action.ToString();
        return await db.WorkspaceRestoreIntents.Where(row => row.Id == claim.Reference.TaskId &&
            row.WorkspaceId == claim.Workspace.Id && row.ArchiveId == claim.Reference.Verification.ArchiveId &&
            row.VerificationId == claim.Reference.Verification.TaskId && row.Lease == lease.Lease &&
            row.LeaseUntilUtc > now && row.Phase == phase && !row.AuthorizationRequired && row.FinishedAtUtc == null &&
            row.ExecutionSubject == claim.Actor.Subject && row.LoginBinding == claim.Actor.LoginBinding)
            .ExecuteUpdateAsync(update => update.SetProperty(row => row.LeaseUntilUtc, now.AddSeconds(90)), token) == 1;
    }

    public Task<bool> RecordAsync(WorkspaceRestoreLease lease, WorkspaceRestoreAcknowledgement receipt, CancellationToken token) =>
        ChangeAsync(lease, (row, job, now) =>
        {
            var claim = lease.Claim;
            if (receipt.Action != claim.Action || receipt.Reference.TaskId != row.Id ||
                receipt.Reference.Verification != claim.Reference.Verification ||
                (row.Phase != "Submit" && (receipt.Reference.RequestSha256 != row.RequestSha256 ||
                    receipt.SubmissionSha256 != row.SubmissionSha256)))
                throw new WorkspaceArchiveException(WorkspaceArchiveFailure.Integrity);
            row.RequestSha256 = receipt.Reference.RequestSha256;
            row.SubmissionSha256 = receipt.SubmissionSha256;
            row.Phase = job.Phase = receipt.Action switch
            {
                WorkspaceRestoreAction.Submit => "Run",
                WorkspaceRestoreAction.Run or WorkspaceRestoreAction.Recover => "Succeeded",
                WorkspaceRestoreAction.Cancel or WorkspaceRestoreAction.Cleanup => "Release",
                WorkspaceRestoreAction.Release => "Released",
                _ => throw new InvalidOperationException("WORKSPACE_RESTORE_PHASE_CHANGED")
            };
            if (row.Phase == "Released")
            {
                row.FinishedAtUtc = job.CompletedAtUtc = now;
                job.State = "Succeeded";
            }
            job.ErrorCode = null;
            Event(job, claim.Actor, "record", now);
        }, token);

    public Task<bool> DeferAsync(WorkspaceRestoreLease lease, WorkspaceRestoreDelay reason, CancellationToken token) =>
        ChangeAsync(lease, (row, job, now) =>
        {
            if (reason == WorkspaceRestoreDelay.Interrupted)
            {
                if (lease.Claim.Action != WorkspaceRestoreAction.Run)
                    throw new InvalidOperationException("WORKSPACE_RESTORE_PHASE_CHANGED");
                row.Phase = job.Phase = "Interrupted";
            }
            row.AuthorizationRequired = reason == WorkspaceRestoreDelay.AuthorizationRequired;
            row.AvailableAtUtc = now.AddSeconds(reason is WorkspaceRestoreDelay.Integrity or WorkspaceRestoreDelay.Unsupported ? 600 : 30);
            job.ErrorCode = reason switch
            {
                WorkspaceRestoreDelay.AuthorizationRequired => "WORKSPACE_RESTORE_AUTHORIZATION_REQUIRED",
                WorkspaceRestoreDelay.Interrupted => "WORKSPACE_RESTORE_INTERRUPTED",
                WorkspaceRestoreDelay.Integrity => "WORKSPACE_RESTORE_INTEGRITY",
                WorkspaceRestoreDelay.Unsupported => "WORKSPACE_RESTORE_UNSUPPORTED",
                _ => "WORKSPACE_RESTORE_UNCONFIRMED"
            };
            Event(job, lease.Claim.Actor, "defer", now);
        }, token);

    private Task<bool> ChangeAsync(WorkspaceRestoreLease lease, Action<WorkspaceRestoreIntent, OperationJob, DateTimeOffset> apply,
        CancellationToken token) => TransactionAsync(async () =>
    {
        var claim = lease.Claim;
        _ = await LockAsync(claim.Workspace.Id, token);
        var row = await IntentAsync(claim.Workspace.Id, claim.Reference.TaskId, token);
        var now = clock.GetUtcNow();
        if (row.Lease != lease.Lease || row.LeaseUntilUtc <= now || row.Phase != claim.Action.ToString() ||
            row.ArchiveId != claim.Reference.Verification.ArchiveId || row.VerificationId != claim.Reference.Verification.TaskId ||
            row.ExecutionSubject != claim.Actor.Subject || row.LoginBinding != claim.Actor.LoginBinding) return false;
        var job = await JobAsync(row, token);
        row.Lease = null;
        row.LeaseUntilUtc = null;
        row.AvailableAtUtc = now;
        job.Version++;
        apply(row, job, now);
        return true;
    }, token);

    private static WorkspaceRestoreView View(WorkspaceRestoreIntent row, OperationJob job) =>
        new(row.Id, row.ArchiveId, row.Phase, row.RequestSha256, row.AuthorizationRequired, row.FinishedAtUtc, job.Version, job.ErrorCode);

    private async Task<WorkspaceDefinition> LockAsync(Guid id, CancellationToken token) =>
        DevelopmentWorkspaceRegistry.Map((await db.DevelopmentWorkspaces.FromSqlInterpolated(
            $"SELECT * FROM development_workspaces WHERE id = {id} FOR UPDATE").ToArrayAsync(token))
            .SingleOrDefault() ?? throw new KeyNotFoundException("WORKSPACE_NOT_FOUND"));

    private async Task<WorkspaceRestoreIntent> IntentAsync(Guid workspaceId, Guid id, CancellationToken token) =>
        (await db.WorkspaceRestoreIntents.FromSqlInterpolated(
            $"SELECT * FROM development_workspace_restores WHERE id = {id} AND workspace_id = {workspaceId} FOR UPDATE")
            .ToArrayAsync(token)).SingleOrDefault() ?? throw new KeyNotFoundException("WORKSPACE_RESTORE_NOT_FOUND");

    private Task<OperationJob> JobAsync(WorkspaceRestoreIntent row, CancellationToken token) =>
        db.OperationJobs.SingleAsync(job => job.Id == row.Id && job.JobType == JobType && job.ResourceId == row.WorkspaceId &&
            job.CompletedAtUtc == null && job.Phase == row.Phase, token);

    private void Event(OperationJob job, TerminalActor actor, string action, DateTimeOffset now)
    {
        db.OperationJobEvents.Add(new() { JobId = job.Id, Sequence = job.Version + 1, State = job.State, Phase = job.Phase,
            MessageCode = job.ErrorCode ?? "WORKSPACE_RESTORE_" + job.Phase.ToUpperInvariant(), OccurredAtUtc = now });
        db.AuditEvents.Add(new() { ActorSubject = actor.Subject, Action = JobType + "." + action, TargetType = "workspace",
            TargetId = job.ResourceId!.Value.ToString("D"), JobId = job.Id, TraceId = actor.TraceId,
            SourceIp = actor.SourceIp, OccurredAtUtc = now });
    }

    private Task<T> TransactionAsync<T>(Func<Task<T>> change, CancellationToken token) =>
        db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(token);
            await db.Database.ExecuteSqlRawAsync("SET LOCAL lock_timeout='3s'; SELECT pg_advisory_xact_lock(41307420)", token);
            var result = await change();
            await db.SaveChangesAsync(token);
            await transaction.CommitAsync(token);
            return result;
        });
}
