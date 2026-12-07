using WhaleDeck.Application.Models;

namespace WhaleDeck.Application.Development;

public sealed record WorkspaceSourceDiffNodeView(string Kind, long? SizeBytes, bool? Executable);
public sealed record WorkspaceSourceDiffEntryView(string Path, string Change, WorkspaceSourceDiffNodeView? Before,
    WorkspaceSourceDiffNodeView? After);
public sealed record WorkspaceSourceDiffPageView(Guid WorkspaceId, Guid ImportId, Guid PreviousImportId, string PlanSha256,
    int Offset, int? NextOffset, int VisibleEntries, int RedactedEntries, WorkspaceSourceDiffEntryView[] Entries);
public sealed record WorkspaceSourceTextDiffView(Guid WorkspaceId, Guid ImportId, Guid PreviousImportId, string PlanSha256,
    string Path, string Status, string? Patch);
public sealed record WorkspaceSourceMergePreviewView(Guid WorkspaceId, Guid ImportId, Guid PreviousImportId,
    string PlanSha256, string[] KeepLocal, string WorkContentSha256, string CandidateContentSha256,
    string ContentSha256, string MergeSha256, int FileCount, int EntryCount, int RetainedEntries, long TotalBytes);

public interface IWorkspaceSourceDiffGateway
{
    Task<WorkspaceSourceDiffPageView> ReadDiffAsync(WorkspaceDefinition workspace, WorkspaceSourceView import,
        TerminalActor actor, int offset, int limit, CancellationToken token);
    Task<WorkspaceSourceTextDiffView> ReadTextDiffAsync(WorkspaceDefinition workspace, WorkspaceSourceView import,
        TerminalActor actor, string path, CancellationToken token);
    Task<WorkspaceSourceMergePreviewView> PreviewMergeAsync(WorkspaceDefinition workspace, WorkspaceSourceView import,
        TerminalActor actor, string[] keepLocal, CancellationToken token, bool publication = false);
}

public sealed class WorkspaceSourceDiffs(WorkspaceSources sources, IWorkspaceSourceStore store, IWorkspaceSourceDiffGateway gateway)
{
    public Task<WorkspaceSourceDiffPageView> ReadAsync(TerminalActor actor, Guid workspaceId, Guid importId,
        string planSha256, int offset, int limit, Func<Task<TerminalActor>> refreshLogin, CancellationToken token)
    {
        if (!WorkspaceSources.Digest(planSha256) || offset is < 0 or >= 20000 || limit is < 1 or > 50)
            throw new ArgumentException("WORKSPACE_SOURCE_DIFF_QUERY_INVALID");
        return ReadScopedAsync(actor, workspaceId, importId, planSha256, refreshLogin,
            (workspace, import) => gateway.ReadDiffAsync(workspace, import, actor, offset, limit, token), token);
    }

    public Task<WorkspaceSourceTextDiffView> ReadTextAsync(TerminalActor actor, Guid workspaceId, Guid importId,
        string planSha256, string path, Func<Task<TerminalActor>> refreshLogin, CancellationToken token)
    {
        if (!WorkspaceSources.Digest(planSha256) || path is not { Length: > 0 and <= 4096 })
            throw new ArgumentException("WORKSPACE_SOURCE_DIFF_QUERY_INVALID");
        return ReadScopedAsync(actor, workspaceId, importId, planSha256, refreshLogin,
            (workspace, import) => gateway.ReadTextDiffAsync(workspace, import, actor, path, token), token);
    }

    public Task<WorkspaceSourceMergePreviewView> PreviewMergeAsync(TerminalActor actor, Guid workspaceId, Guid importId,
        string planSha256, string[] keepLocal, Func<Task<TerminalActor>> refreshLogin, CancellationToken token)
    {
        if (!WorkspaceSources.Digest(planSha256) || keepLocal is not { Length: > 0 and <= 32 } ||
            keepLocal.Any(path => path is not { Length: > 0 and <= 4096 }))
            throw new WorkspaceSourceException(WorkspaceSourceFailure.Rejected);
        return ReadScopedAsync(actor, workspaceId, importId, planSha256, refreshLogin,
            (workspace, import) => gateway.PreviewMergeAsync(workspace, import, actor, keepLocal, token), token);
    }

    public async Task<WorkspaceSourceView> ConfirmMergeAsync(TerminalActor actor, Guid workspaceId, Guid importId, string planSha256,
        WorkspaceSourceMergeSelection selection, Func<Task<TerminalActor>> refreshLogin, CancellationToken token)
    {
        if (!WorkspaceSources.Digest(planSha256) || !WorkspaceSources.ValidMerge(selection))
            throw new WorkspaceSourceException(WorkspaceSourceFailure.Rejected);
        var workspace = await sources.RequireAsync(actor, workspaceId, importId, token);
        var import = await store.FindAsync(workspaceId, importId, actor.Subject, token)
            ?? throw new KeyNotFoundException("WORKSPACE_SOURCE_NOT_FOUND");
        if (import is not { PreviousImportId: not null, Git: { } git, Plan.Update: not null } ||
            import.Plan.PlanSha256 != planSha256)
            throw new WorkspaceSourceException(WorkspaceSourceFailure.Conflict);
        var paths = selection.KeepLocal.Order(StringComparer.Ordinal).ToArray();
        if (import.State == WorkspaceSources.Staged)
        {
            _ = sources.RequireGitGrant(actor, git.RepositoryId);
            var result = await gateway.PreviewMergeAsync(workspace, import, actor, paths, token, publication: true);
            if (result.MergeSha256 != selection.MergeSha256)
                throw new WorkspaceSourceException(WorkspaceSourceFailure.Conflict);
            var live = await RequireLiveLoginAsync(actor, refreshLogin);
            _ = sources.RequireGitGrant(live, git.RepositoryId);
            _ = await sources.RequireAsync(live, workspaceId, importId, token);
        }
        return await store.ConfirmAsync(workspaceId, importId, actor,
            new(planSha256, WorkspaceSources.SelectiveMerge, selection with { KeepLocal = paths }), token);
    }

    private async Task<T> ReadScopedAsync<T>(TerminalActor actor, Guid workspaceId, Guid importId, string planSha256,
        Func<Task<TerminalActor>> refreshLogin, Func<WorkspaceDefinition, WorkspaceSourceView, Task<T>> read, CancellationToken token)
    {
        var workspace = await sources.RequireAsync(actor, workspaceId, importId, token);
        var import = RequirePlan(await store.FindAsync(workspaceId, importId, actor.Subject, token)
            ?? throw new KeyNotFoundException("WORKSPACE_SOURCE_NOT_FOUND"));
        var result = await read(workspace, import);
        var live = await RequireLiveLoginAsync(actor, refreshLogin);
        RequirePlan(await sources.GetAsync(live, workspaceId, importId, token));
        return result;

        WorkspaceSourceView RequirePlan(WorkspaceSourceView item)
        {
            if (item is not { State: WorkspaceSources.Staged, PreviousImportId: not null, Plan.Update: not null } ||
                item.Plan.PlanSha256 != planSha256)
                throw new WorkspaceSourceException(WorkspaceSourceFailure.Conflict);
            return item;
        }
    }

    private static async Task<TerminalActor> RequireLiveLoginAsync(TerminalActor actor, Func<Task<TerminalActor>> refreshLogin)
    {
        var live = await refreshLogin();
        return live.Subject == actor.Subject && live.LoginBinding == actor.LoginBinding ? live :
            throw new UnauthorizedAccessException("WORKSPACE_SOURCE_LOGIN_CHANGED");
    }
}
