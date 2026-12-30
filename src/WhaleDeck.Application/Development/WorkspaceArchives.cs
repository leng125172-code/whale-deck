using System.Text.Json.Serialization;
using WhaleDeck.Application.Models;

namespace WhaleDeck.Application.Development;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WorkspaceArchiveBegin(long ExpectedEpoch);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WorkspaceArchiveConfirmation(string PlanSha256);
public sealed record WorkspaceArchiveView(Guid ArchiveId, Guid WorkspaceId, string State, string Phase, string? Code,
    bool AwaitingConfirmation, bool AuthorizationRequired, bool CancelRequested, string? PlanJson, string? CaptureJson,
    string? VerifyJson, DateTimeOffset? CompletedAtUtc)
{
    public bool RetainsSource { get; } = true;
    public bool ReservesBudget { get; } = true;
}
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WorkspaceRestoreLookup(Guid TaskId, string RequestSha256);
public sealed record WorkspaceRestoreProgress(Guid ArchiveId, Guid TaskId, string Status);
public sealed record WorkspaceArchivePage(IReadOnlyList<WorkspaceArchiveView> Items, Guid? NextBefore);
public sealed record WorkspaceArchiveClaim(WorkspaceArchiveView View, WorkspaceDefinition Workspace,
    WorkspaceArchiveTask Task, TerminalActor Actor, Guid Lease);
public interface IWorkspaceArchiveStore
{
    Task<WorkspaceArchiveView> BeginAsync(TerminalActor actor, WorkspaceDefinition workspace, Guid key, long epoch, CancellationToken token);
    Task<WorkspaceArchivePage> HistoryAsync(Guid workspaceId, Guid? before, int limit, CancellationToken token);
    Task<WorkspaceArchiveView?> CurrentAsync(Guid workspaceId, CancellationToken token);
    Task<WorkspaceArchiveView?> GetAsync(Guid workspaceId, Guid archiveId, CancellationToken token);
    Task<WorkspaceArchiveView> ConfirmAsync(TerminalActor actor, Guid workspaceId, Guid archiveId, string planSha256, CancellationToken token);
    Task<WorkspaceArchiveView> CancelAsync(TerminalActor actor, Guid workspaceId, Guid archiveId, CancellationToken token);
    Task<WorkspaceArchiveView> ReauthorizeAsync(TerminalActor actor, Guid workspaceId, Guid archiveId, CancellationToken token);
    Task<WorkspaceArchiveTask> VerifiedTaskAsync(WorkspaceDefinition workspace, Guid archiveId, CancellationToken token);
    Task<WorkspaceArchiveClaim?> ClaimAsync(CancellationToken token);
    Task<bool> MarkDispatchAsync(WorkspaceArchiveClaim claim, CancellationToken token);
    Task RecordAsync(WorkspaceArchiveClaim claim, WorkspaceArchiveTaskProof proof, CancellationToken token);
    Task<bool> AuthorizationLostAsync(WorkspaceArchiveClaim claim, CancellationToken token);
    Task DeferAsync(WorkspaceArchiveClaim claim, string code, CancellationToken token);
    Task DeferUndispatchedAsync(WorkspaceArchiveClaim claim, string code, CancellationToken token);
}

public sealed class WorkspaceArchives(WorkspaceReportAuthorization authorization, DevelopmentWorkspaces development,
    IDevelopmentWorkspaceRegistry registry, WorkspaceRegistrationPolicy policy, IWorkspaceArchiveStore store, IWorkspaceRestoreObserver restores) : IWorkspaceRestoreAccess
{
    public const string JobType = "development.workspace.archive";
    public async Task<WorkspaceArchiveView> BeginAsync(TerminalActor actor, Guid workspaceId, Guid key, WorkspaceArchiveBegin input, CancellationToken token)
    {
        if (key == Guid.Empty || input.ExpectedEpoch < 2 || input.ExpectedEpoch % 2 != 0)
            throw new ArgumentException("WORKSPACE_ARCHIVE_REQUEST_INVALID");
        var workspace = await RequireAsync(actor, workspaceId, token);
        RequireRoot(workspace);
        return await store.BeginAsync(actor, workspace, key, input.ExpectedEpoch, token);
    }
    public async Task<WorkspaceArchivePage> HistoryAsync(TerminalActor actor, Guid id, Guid? before, int limit,
        CancellationToken token)
    {
        _ = await RequireAsync(actor, id, token);
        if (limit is < 1 or > 20 || before == Guid.Empty)
            throw new ArgumentException("WORKSPACE_ARCHIVE_PAGE_INVALID");
        return await store.HistoryAsync(id, before, limit, token);
    }

    public async Task<WorkspaceArchiveView?> CurrentAsync(TerminalActor actor, Guid id, CancellationToken token)
    {
        _ = await RequireAsync(actor, id, token);
        return await store.CurrentAsync(id, token);
    }
    public async Task<WorkspaceArchiveView> GetAsync(TerminalActor actor, Guid id, Guid archiveId, CancellationToken token)
    {
        _ = await RequireAsync(actor, id, token);
        return await store.GetAsync(id, archiveId, token) ?? throw new KeyNotFoundException("WORKSPACE_ARCHIVE_NOT_FOUND");
    }
    public async Task<WorkspaceArchiveView> ConfirmAsync(TerminalActor actor, Guid id, Guid archiveId, WorkspaceArchiveConfirmation input, CancellationToken token)
    {
        RequireRoot(await RequireAsync(actor, id, token));
        if (input.PlanSha256 is not { Length: 64 } || input.PlanSha256.Any(c => c is not (>= 'a' and <= 'f' or >= '0' and <= '9')))
            throw new ArgumentException("WORKSPACE_ARCHIVE_CONFIRMATION_INVALID");
        return await store.ConfirmAsync(actor, id, archiveId, input.PlanSha256, token);
    }
    public async Task<WorkspaceArchiveView> CancelAsync(TerminalActor actor, Guid id, Guid archiveId, CancellationToken token)
    {
        _ = await RequireAsync(actor, id, token);
        return await store.CancelAsync(actor, id, archiveId, token);
    }
    public async Task<WorkspaceArchiveView> ReauthorizeAsync(TerminalActor actor, Guid id, Guid archiveId, CancellationToken token)
    {
        RequireRoot(await RequireAsync(actor, id, token));
        return await store.ReauthorizeAsync(actor, id, archiveId, token);
    }
    public async Task<WorkspaceRestoreProgress> ObserveRestoreAsync(TerminalActor actor, Guid id, Guid archiveId,
        WorkspaceRestoreLookup lookup, CancellationToken token)
    {
        if (archiveId == Guid.Empty || lookup.TaskId == Guid.Empty || lookup.TaskId == archiveId ||
            lookup.RequestSha256 is not { Length: 64 } || lookup.RequestSha256.Any(c => c is not (>= 'a' and <= 'f' or >= '0' and <= '9')))
            throw new ArgumentException("WORKSPACE_RESTORE_LOOKUP_INVALID");
        var workspace = await RequireAsync(actor, id, token);
        RequireRoot(workspace);
        var verification = await store.VerifiedTaskAsync(workspace, archiveId, token);
        if (lookup.TaskId == verification.TaskId) throw new ArgumentException("WORKSPACE_RESTORE_LOOKUP_INVALID");
        var reference = new WorkspaceRestoreReference(lookup.TaskId, verification, lookup.RequestSha256);
        var result = await restores.ObserveRestoreAsync(actor, workspace, reference, token);
        // A session, group or workspace can change while the host is busy.
        var current = await RequireAsync(actor, id, token);
        RequireRoot(current);
        if (current.Version != workspace.Version || current.LifecycleVersion != workspace.LifecycleVersion ||
            current.LifecycleState != WorkspaceLifecycle.Stopped || current.State != WorkspaceStorageAllocation.Allocated ||
            current.EnvironmentSha256 != workspace.EnvironmentSha256 || current.StorageRootId != workspace.StorageRootId ||
            current.OwnerSubject != workspace.OwnerSubject)
            throw new InvalidOperationException("WORKSPACE_ARCHIVE_STATE_CHANGED");
        if (result.TaskId != lookup.TaskId || result.RequestSha256 != lookup.RequestSha256)
            throw new WorkspaceArchiveException(WorkspaceArchiveFailure.Integrity);
        return new(archiveId, result.TaskId, result.Status);
    }

    public async Task RequireRestoreAsync(WorkspaceRestoreClaim claim, CancellationToken token)
    {
        var current = await RequireAsync(claim.Actor, claim.Workspace.Id, token);
        RequireRoot(current);
        var expected = claim.Workspace;
        if (current.Id != expected.Id || current.Version != expected.Version ||
            current.LifecycleVersion != expected.LifecycleVersion || current.OwnerSubject != expected.OwnerSubject ||
            current.StorageRootId != expected.StorageRootId || current.EnvironmentSha256 != expected.EnvironmentSha256 ||
            current.State != WorkspaceStorageAllocation.Allocated || current.LifecycleState != WorkspaceLifecycle.Stopped ||
            current.Budget != expected.Budget ||
            await store.VerifiedTaskAsync(current, claim.Reference.Verification.ArchiveId, token) != claim.Reference.Verification)
            throw new UnauthorizedAccessException("WORKSPACE_RESTORE_BINDING_REVOKED");
    }

    internal async Task RequireExecutionAsync(WorkspaceArchiveClaim claim, CancellationToken token)
    {
        var current = await RequireAsync(claim.Actor, claim.Workspace.Id, token);
        RequireRoot(current);
        if (current.State != WorkspaceStorageAllocation.Allocated || current.LifecycleState != WorkspaceLifecycle.Stopped ||
            current.LifecycleVersion != claim.Task.ExpectedEpoch || current.EnvironmentSha256 != claim.Workspace.EnvironmentSha256)
            throw new UnauthorizedAccessException("WORKSPACE_ARCHIVE_BINDING_REVOKED");
    }
    internal async Task<WorkspaceDefinition> RequireRestoreWorkspaceAsync(TerminalActor actor, Guid id, CancellationToken token)
    {
        var workspace = await RequireAsync(actor, id, token);
        RequireRoot(workspace);
        return workspace;
    }

    private async Task<WorkspaceDefinition> RequireAsync(TerminalActor actor, Guid id, CancellationToken token)
    {
        var current = await authorization.ResolveAsync(actor, token);
        if (!current.IsAdministrator) await development.RequireCreatorAsync(actor, token);
        return await registry.FindAsync(id, current.IsAdministrator ? null : actor.Subject, token)
            ?? throw new KeyNotFoundException("WORKSPACE_NOT_FOUND");
    }
    private void RequireRoot(WorkspaceDefinition workspace)
    {
        if (!policy.StorageRootIds.Contains(workspace.StorageRootId, StringComparer.Ordinal))
            throw new UnauthorizedAccessException("WORKSPACE_ARCHIVE_ROOT_REVOKED");
    }
}
