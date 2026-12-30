using System.Text.Json.Serialization;
using WhaleDeck.Application.Models;

namespace WhaleDeck.Application.Development;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WorkspaceRestoreBegin(long ExpectedEpoch, string ReceiptSha256, bool Confirmed);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WorkspaceRestoreControl(string Action, long? ExpectedVersion, string? RequestSha256, bool Confirmed);

public sealed class WorkspaceRestores(WorkspaceArchives access, IWorkspaceArchiveStore archives, IWorkspaceRestoreStore store)
{
    public async Task<WorkspaceRestoreView> BeginAsync(TerminalActor actor, Guid id, Guid archiveId, Guid key,
        WorkspaceRestoreBegin input, CancellationToken token)
    {
        if (!input.Confirmed || key == Guid.Empty || archiveId == Guid.Empty || input.ExpectedEpoch < 2 ||
            input.ExpectedEpoch % 2 != 0 || !Digest(input.ReceiptSha256))
            throw new ArgumentException("WORKSPACE_RESTORE_CONFIRMATION_INVALID");
        var workspace = await access.RequireRestoreWorkspaceAsync(actor, id, token);
        var proof = await archives.VerifiedTaskAsync(workspace, archiveId, token);
        if (proof.ExpectedEpoch != input.ExpectedEpoch || proof.ReceiptSha256 != input.ReceiptSha256)
            throw new InvalidOperationException("WORKSPACE_RESTORE_ARCHIVE_CHANGED");
        return await store.BeginAsync(actor, workspace, archiveId, key, token);
    }

    public async Task<WorkspaceRestoreView?> FindAsync(TerminalActor actor, Guid id, Guid archiveId, Guid? taskId,
        CancellationToken token)
    {
        _ = await access.RequireRestoreWorkspaceAsync(actor, id, token);
        var view = await store.FindAsync(id, archiveId, taskId, token);
        if (taskId.HasValue && view is null) throw new KeyNotFoundException("WORKSPACE_RESTORE_NOT_FOUND");
        return view;
    }

    public async Task<WorkspaceRestoreView> ControlAsync(TerminalActor actor, Guid id, Guid archiveId, Guid taskId,
        WorkspaceRestoreControl control, CancellationToken token)
    {
        if (!control.Confirmed || control.ExpectedVersion is null or < 0 ||
            control.Action is not ("recover" or "cleanup" or "cancel" or "authorize") ||
            (control.RequestSha256 is null ? control.Action != "authorize" : !Digest(control.RequestSha256)))
            throw new ArgumentException("WORKSPACE_RESTORE_CONTROL_INVALID");
        var workspace = await access.RequireRestoreWorkspaceAsync(actor, id, token);
        return await store.ControlAsync(actor, workspace, archiveId, taskId, control, token);
    }

    private static bool Digest(string value) => value is { Length: 64 } &&
        value.All(c => c is >= 'a' and <= 'f' or >= '0' and <= '9');
}
