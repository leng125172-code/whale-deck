using WhaleDeck.Application.Models;

namespace WhaleDeck.Application.Development;

public sealed record WorkspaceRestoreReference(Guid TaskId, WorkspaceArchiveTask Verification, string RequestSha256);
public sealed record WorkspaceRestoreState(Guid TaskId, string RequestSha256, string SubmissionSha256, string Status);

public interface IWorkspaceRestoreObserver
{
    Task<WorkspaceRestoreState> ObserveRestoreAsync(TerminalActor actor, WorkspaceDefinition workspace,
        WorkspaceRestoreReference restore, CancellationToken token);
}
