using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using WhaleDeck.Application.Development;
using WhaleDeck.Application.Models;
using WhaleDeck.Domain.Entities;

namespace WhaleDeck.Infrastructure.Persistence;

public sealed class WorkspaceSessionRepository(PlatformDbContext db, TimeProvider clock) : IWorkspaceSessionStore
{
    private const int WorkspaceLimit = 4;
    private const int ActorLimit = 8;
    private const int HostLimit = 64;
    private static readonly TimeSpan Lease = TimeSpan.FromSeconds(20);

    public Task IssueAsync(TerminalActor actor, WorkspaceDefinition workspace, WorkspaceSessionRecord candidate, CancellationToken token) =>
        TransactionAsync(async () =>
        {
            // One workstation-wide lock makes all three admission budgets atomic.
            await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(1464084307, 15)", token);
            var existing = await db.WorkspaceSessions.AsNoTracking().SingleOrDefaultAsync(row => row.Id == candidate.Id, token);
            if (existing is not null)
            {
                if (existing.State != "Issued" || existing.GrantSha256 != candidate.GrantSha256 ||
                    existing.GrantExpiresAtUtc <= clock.GetUtcNow())
                    throw new InvalidOperationException("WORKSPACE_SESSION_TICKET_USED_OR_EXPIRED");
                return true;
            }
            await WorkspaceMutationFence.RequireActiveAsync(db, workspace.Id, actor.Subject, token, workspace);
            if (!await IsRunActiveAsync(db, workspace.Id, actor.Subject, candidate.RunId, token))
                throw new InvalidOperationException("WORKSPACE_SESSION_RUN_UNAVAILABLE");
            var now = clock.GetUtcNow();
            if (candidate.GrantExpiresAtUtc <= now) throw new InvalidOperationException("WORKSPACE_SESSION_TICKET_USED_OR_EXPIRED");
            var open = db.WorkspaceSessions.Where(row => row.ClosedAtUtc == null &&
                (row.State == "Issued" && row.GrantExpiresAtUtc > now || row.State == "Active" && row.LeaseUntilUtc > now));
            if (await open.Take(HostLimit).CountAsync(token) == HostLimit ||
                await open.Where(row => row.ActorSubject == actor.Subject).Take(ActorLimit).CountAsync(token) == ActorLimit ||
                await open.Where(row => row.WorkspaceId == workspace.Id).Take(WorkspaceLimit).CountAsync(token) == WorkspaceLimit)
                throw new InvalidOperationException("WORKSPACE_SESSION_LIMIT");
            db.WorkspaceSessions.Add(candidate);
            Audit(actor, candidate, "development.workspace.session.issued", "Issued", now);
            return true;
        }, token);

    public Task<WorkspaceSessionLease> ClaimAsync(TerminalActor actor, WorkspaceDefinition workspace, WorkspaceSessionTarget target,
        Guid sessionId, string claimSha256, CancellationToken token) => TransactionAsync(async () =>
    {
        await WorkspaceMutationFence.RequireActiveAsync(db, workspace.Id, actor.Subject, token, workspace);
        if (!await IsRunActiveAsync(db, workspace.Id, actor.Subject, target.RunId, token))
            throw new InvalidOperationException("WORKSPACE_SESSION_RUN_UNAVAILABLE");
        var row = await LockOwnedAsync(db, actor, workspace.Id, sessionId, token)
            ?? throw new KeyNotFoundException("WORKSPACE_SESSION_NOT_FOUND");
        var now = clock.GetUtcNow();
        if (!Matches(row, workspace, target) || row.State != "Issued" || now < row.CreatedAtUtc || row.GrantExpiresAtUtc <= now ||
            !CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(row.GrantSha256), Encoding.ASCII.GetBytes(claimSha256)))
            throw new InvalidOperationException("WORKSPACE_SESSION_TICKET_USED_OR_EXPIRED");
        row.State = "Active";
        row.ClaimedAtUtc = now;
        Audit(actor, row, "development.workspace.session.claimed", "Active", now);
        return Extend(row, now);
    }, token);

    public Task<WorkspaceSessionLease?> RenewAsync(TerminalActor actor, WorkspaceDefinition workspace, WorkspaceSessionTarget target,
        Guid sessionId, CancellationToken token) => TransactionAsync<WorkspaceSessionLease?>(async () =>
    {
        await WorkspaceMutationFence.RequireActiveAsync(db, workspace.Id, actor.Subject, token, workspace);
        var row = await LockActiveAsync(db, actor, workspace, target, sessionId, clock, token);
        return row is null ? null : Extend(row, clock.GetUtcNow());
    }, token);

    public Task CloseAsync(TerminalActor actor, Guid workspaceId, Guid sessionId, string code, CancellationToken token) =>
        TransactionAsync(async () =>
        {
            var row = await LockOwnedAsync(db, actor, workspaceId, sessionId, token);
            if (row is null || row.State == "Closed") return false;
            var now = clock.GetUtcNow();
            row.State = "Closed";
            var opened = row.ClaimedAtUtc ?? row.CreatedAtUtc;
            row.ClosedAtUtc = now < opened ? opened : now;
            row.CloseCode = code;
            row.LeaseUntilUtc = null;
            Audit(actor, row, "development.workspace.session.closed", code, now);
            return true;
        }, token);

    internal static Task<int> RevokeWorkspaceAsync(PlatformDbContext db, Guid workspaceId, DateTimeOffset now, CancellationToken token) =>
        db.WorkspaceSessions.Where(row => row.WorkspaceId == workspaceId && row.ClosedAtUtc == null)
            .ExecuteUpdateAsync(change => change.SetProperty(row => row.State, "Closed")
                .SetProperty(row => row.ClosedAtUtc, row => (row.ClaimedAtUtc ?? row.CreatedAtUtc) > now
                    ? (row.ClaimedAtUtc ?? row.CreatedAtUtc) : now)
                .SetProperty(row => row.CloseCode, WorkspaceSessions.Revoked)
                .SetProperty(row => row.LeaseUntilUtc, (DateTimeOffset?)null), token);

    internal static async Task RequireDesktopTestLeaseAsync(PlatformDbContext db, TerminalActor actor,
        WorkspaceDefinition workspace, WorkspaceDesktopTestSession desktop, TimeProvider clock, CancellationToken token)
    {
        // The caller holds the workspace fence. Freeze the IDE and its pairing
        // through the queued write so close or run cancellation has a clear order.
        if (desktop.Target.WorkspaceId != workspace.Id ||
            desktop.Target is not { Kind: "ide", Name: WorkspaceSessions.DesktopTargetName, RunId: not null } ||
            await LockActiveAsync(db, actor, workspace, desktop.Target, desktop.SessionId, clock, token) is null ||
            desktop.AccessExpiresAtUtc <= clock.GetUtcNow())
            throw new UnauthorizedAccessException("WORKSPACE_DESKTOP_TEST_SESSION_ENDED");
    }

    private static async Task<WorkspaceSessionRecord?> LockActiveAsync(PlatformDbContext db, TerminalActor actor,
        WorkspaceDefinition workspace, WorkspaceSessionTarget target, Guid sessionId, TimeProvider clock, CancellationToken token)
    {
        if (!await IsRunActiveAsync(db, workspace.Id, actor.Subject, target.RunId, token)) return null;
        var row = await LockOwnedAsync(db, actor, workspace.Id, sessionId, token);
        var now = clock.GetUtcNow();
        return row is { State: "Active" } && Matches(row, workspace, target) &&
            row.ClaimedAtUtc <= now && row.LeaseUntilUtc > now && row.ExpiresAtUtc > now ? row : null;
    }

    private static async Task<bool> IsRunActiveAsync(PlatformDbContext db, Guid workspaceId, string owner, Guid? runId,
        CancellationToken token)
    {
        if (runId is null) return true;
        // Freeze the job and intent through claim/renewal so a concurrent finish
        // or cancellation cannot admit fresh authority against a stopped run.
        var active = await db.Database.SqlQuery<Guid>($"""
            SELECT run.id AS "Value" FROM development_workspace_runs AS run
            JOIN operation_jobs AS job ON job.id = run.id
            WHERE run.id = {runId} AND run.workspace_id = {workspaceId} AND job.resource_id = {workspaceId}
              AND job.actor_subject = {owner} AND job.job_type = {WorkspaceRuns.JobType}
              AND run.finished_at_utc IS NULL AND job.state = 'Running' AND job.cancel_requested_at_utc IS NULL
            FOR SHARE OF run, job
            """).ToArrayAsync(token);
        return active.Length == 1;
    }

    private static async Task<WorkspaceSessionRecord?> LockOwnedAsync(PlatformDbContext db, TerminalActor actor, Guid workspaceId,
        Guid id, CancellationToken token) =>
        (await db.WorkspaceSessions.FromSqlInterpolated($"""
            SELECT * FROM development_workspace_sessions
            WHERE id = {id} AND workspace_id = {workspaceId} AND actor_subject = {actor.Subject} AND login_binding = {actor.LoginBinding}
            FOR UPDATE
            """).ToArrayAsync(token)).SingleOrDefault();

    private static bool Matches(WorkspaceSessionRecord row, WorkspaceDefinition workspace, WorkspaceSessionTarget target) =>
        row.WorkspaceVersion == workspace.Version && row.LifecycleVersion == workspace.LifecycleVersion &&
        row.EnvironmentSha256 == workspace.EnvironmentSha256 && row.Kind == target.Kind && row.InstanceId == target.InstanceId &&
        row.TargetName == target.Name && row.RunId == target.RunId && row.Origin == target.Origin;

    private static WorkspaceSessionLease Extend(WorkspaceSessionRecord row, DateTimeOffset now)
    {
        var until = now.Add(Lease);
        if (until > row.ExpiresAtUtc) until = row.ExpiresAtUtc;
        row.LeaseUntilUtc = until;
        return new(row.Id, until, row.ExpiresAtUtc);
    }

    private void Audit(TerminalActor actor, WorkspaceSessionRecord row, string action, string result, DateTimeOffset now) =>
        db.AuditEvents.Add(new()
        {
            ActorSubject = actor.Subject, Action = action, TargetType = "development-workspace-session",
            TargetId = row.Id.ToString("D"), Result = result, TraceId = actor.TraceId, SourceIp = actor.SourceIp, OccurredAtUtc = now,
            DetailJson = JsonSerializer.Serialize(new { row.WorkspaceId, row.RunId, row.Kind, row.TargetName, row.InstanceId })
        });

    private Task<T> TransactionAsync<T>(Func<Task<T>> action, CancellationToken token) => db.Database.CreateExecutionStrategy().ExecuteAsync<T>(async _ =>
    {
        db.ChangeTracker.Clear();
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        await db.Database.ExecuteSqlRawAsync("SET LOCAL lock_timeout='3s'", token);
        var result = await action();
        await db.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
        return result;
    }, token);
}
