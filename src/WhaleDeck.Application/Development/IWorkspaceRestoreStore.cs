using WhaleDeck.Application.Models;

namespace WhaleDeck.Application.Development;

public sealed record WorkspaceRestoreView(Guid TaskId, Guid ArchiveId, string Phase, string? RequestSha256,
    bool AuthorizationRequired, DateTimeOffset? FinishedAtUtc);
public sealed record WorkspaceRestoreLease(Guid Lease, WorkspaceRestoreClaim Claim);

public interface IWorkspaceRestoreStore
{
    Task<WorkspaceRestoreView> BeginAsync(TerminalActor actor, WorkspaceDefinition workspace, Guid archiveId,
        Guid key, CancellationToken token);
    Task<WorkspaceRestoreLease?> ClaimAsync(CancellationToken token);
    Task<bool> RecordAsync(WorkspaceRestoreLease lease, WorkspaceRestoreAcknowledgement receipt, CancellationToken token);
    Task<bool> DeferAsync(WorkspaceRestoreLease lease, bool authorizationRequired, CancellationToken token);
}
