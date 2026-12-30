using WhaleDeck.Application.Models;

namespace WhaleDeck.Application.Development;

public sealed record WorkspaceRestoreClaim(TerminalActor Actor, WorkspaceDefinition Workspace,
    WorkspaceRestoreReference Reference, string SubmissionSha256, WorkspaceRestoreAction Action);

public interface IWorkspaceRestoreAccess
{
    Task RequireRestoreAsync(WorkspaceRestoreClaim claim, CancellationToken token);
}

// One authorized step per claim. The caller persists the submission receipt before
// dispatching any other command. A missing acknowledgement never implies success.
public sealed class WorkspaceRestoreDispatcher(IWorkspaceRestoreAccess access, IWorkspaceRestoreObserver observer,
    IWorkspaceRestoreExecutor executor)
{
    public async Task<WorkspaceRestoreAcknowledgement> DispatchAsync(WorkspaceRestoreClaim claim, CancellationToken token)
    {
        var (actor, workspace, reference, submission, action) = claim;
        var verification = reference.Verification;
        if (workspace.State != WorkspaceStorageAllocation.Allocated || workspace.LifecycleState != WorkspaceLifecycle.Stopped ||
            workspace.LifecycleVersion != verification.ExpectedEpoch || verification.ExpectedEpoch < 2 ||
            verification.Phase != "verify" || reference.TaskId == Guid.Empty || reference.TaskId == verification.ArchiveId ||
            reference.TaskId == verification.TaskId || !Enum.IsDefined(action) ||
            (action == WorkspaceRestoreAction.Submit
                ? reference.RequestSha256 != "" || submission != ""
                : !Digest(reference.RequestSha256) || !Digest(submission)))
            throw new ArgumentException("WORKSPACE_RESTORE_BINDING_INVALID");

        await access.RequireRestoreAsync(claim, token);
        if (action != WorkspaceRestoreAction.Submit)
        {
            var state = await observer.ObserveRestoreAsync(actor, workspace, reference, token);
            await access.RequireRestoreAsync(claim, token);
            if (state.TaskId != reference.TaskId || state.RequestSha256 != reference.RequestSha256 ||
                state.SubmissionSha256 != submission)
                throw new WorkspaceArchiveException(WorkspaceArchiveFailure.Integrity);
            switch (action, state.Status)
            {
                case (WorkspaceRestoreAction.Run or WorkspaceRestoreAction.Recover, "Succeeded"):
                case (WorkspaceRestoreAction.Cancel, "Cancelled"):
                case (WorkspaceRestoreAction.Cleanup, "Cleaned"):
                    return new(reference, submission, action);
                case (WorkspaceRestoreAction.Run, "Pending"):
                case (WorkspaceRestoreAction.Recover, "Interrupted"):
                case (WorkspaceRestoreAction.Cancel, "Pending" or "Interrupted" or "Cleaning"):
                case (WorkspaceRestoreAction.Cleanup, "Succeeded" or "Cleaning"):
                case (WorkspaceRestoreAction.Release, "Cancelled" or "Cleaned"):
                    break;
                case (WorkspaceRestoreAction.Run, "Interrupted"):
                    throw new WorkspaceRestoreInterruptedException();
                case (_, "Running"):
                    throw new WorkspaceArchiveException(WorkspaceArchiveFailure.Retryable);
                default:
                    throw new InvalidOperationException("WORKSPACE_RESTORE_PHASE_CHANGED");
            }
        }
        token.ThrowIfCancellationRequested();
        var receipt = await executor.ExecuteRestoreAsync(actor, workspace, reference, action, token);
        await access.RequireRestoreAsync(claim, token);
        if (receipt.Action != action || receipt.Reference.TaskId != reference.TaskId ||
            receipt.Reference.Verification != verification || !Digest(receipt.Reference.RequestSha256) ||
            !Digest(receipt.SubmissionSha256) || (action != WorkspaceRestoreAction.Submit &&
                (receipt.Reference != reference || receipt.SubmissionSha256 != submission)))
            throw new WorkspaceArchiveException(WorkspaceArchiveFailure.Integrity);
        return receipt;
    }

    private static bool Digest(string value) => value is { Length: 64 } &&
        value.All(c => c is >= 'a' and <= 'f' or >= '0' and <= '9');
}
