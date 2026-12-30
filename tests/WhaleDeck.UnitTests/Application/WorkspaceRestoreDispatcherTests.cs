using WhaleDeck.Application.Development;
using WhaleDeck.Application.Models;
using static WhaleDeck.Application.Development.WorkspaceRestoreAction;

namespace WhaleDeck.UnitTests.Application;

public sealed partial class WorkspaceRestoreDispatcherTests
{
    private static readonly string Request = new('a', 64);
    private static readonly string Submission = new('b', 64);

    private static WorkspaceRestoreClaim Claim(WorkspaceRestoreAction action) => new(
        new("owner", null, [], "login", "trace", null),
        new WorkspaceDefinition(Guid.NewGuid(), "test", "owner", "storage", WorkspaceStorageAllocation.Allocated,
            1, new(1000, 512, 4096), new(1, []), Request, DateTimeOffset.UtcNow)
            { LifecycleState = WorkspaceLifecycle.Stopped, LifecycleVersion = 2 },
        new(Guid.NewGuid(), new(Guid.NewGuid(), Guid.NewGuid(), "verify", 2, Request, Submission),
            action == Submit ? "" : Request), action == Submit ? "" : Submission, action);

    [Theory]
    [InlineData(Submit, "", 1)]
    [InlineData(Run, "Pending", 1)]
    [InlineData(Run, "Succeeded", 0)]
    [InlineData(Recover, "Succeeded", 0)]
    [InlineData(Recover, "Interrupted", 1)]
    [InlineData(Cancel, "Pending", 1)]
    [InlineData(Cancel, "Interrupted", 1)]
    [InlineData(Cancel, "Cleaning", 1)]
    [InlineData(Cancel, "Cancelled", 0)]
    [InlineData(Cleanup, "Cleaning", 1)]
    [InlineData(Cleanup, "Succeeded", 1)]
    [InlineData(Cleanup, "Cleaned", 0)]
    [InlineData(Release, "Cleaned", 1)]
    [InlineData(Release, "Cancelled", 1)]
    public async Task DispatchesOnlyOutstandingWork(WorkspaceRestoreAction action, string status, int writes)
    {
        var host = new Host(status);
        var claim = Claim(action);
        var result = await host.Dispatcher.DispatchAsync(claim, CancellationToken.None);
        Assert.Equal(new WorkspaceRestoreAcknowledgement(claim.Reference with { RequestSha256 = Request }, Submission, action), result);
        Assert.Equal(writes, host.Writes);
        Assert.Equal(action == Submit ? 0 : 1, host.Reads);
        Assert.Equal(1 + host.Reads + writes, host.Checks);
    }

    [Theory]
    [InlineData(Release, "Succeeded")]
    [InlineData(Release, "Cleaning")]
    [InlineData(Cancel, "Succeeded")]
    [InlineData(Cleanup, "Interrupted")]
    [InlineData(Recover, "Pending")]
    [InlineData(Run, "Unknown")]
    public async Task NeverChangesRequestedAction(WorkspaceRestoreAction action, string status)
    {
        var host = new Host(status);
        await Assert.ThrowsAsync<InvalidOperationException>(() => host.Dispatcher.DispatchAsync(Claim(action), CancellationToken.None));
        Assert.Equal(0, host.Writes);
    }

    [Theory]
    [InlineData(1, 0)]
    [InlineData(2, 0)]
    [InlineData(3, 1)]
    public async Task ChecksAccessAcrossEveryCall(int deny, int writes)
    {
        var host = new Host("Pending", deny);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => host.Dispatcher.DispatchAsync(Claim(Run), CancellationToken.None));
        Assert.Equal(writes, host.Writes);
    }

    [Theory]
    [InlineData("Running", false, false, WorkspaceArchiveFailure.Retryable)]
    [InlineData("Pending", true, false, WorkspaceArchiveFailure.Integrity)]
    [InlineData("Pending", false, true, WorkspaceArchiveFailure.Integrity)]
    public async Task RejectsBusyOrUnboundTask(string status, bool badState, bool badReceipt, WorkspaceArchiveFailure failure)
    {
        var host = new Host(status, badState: badState, badReceipt: badReceipt);
        var error = await Assert.ThrowsAsync<WorkspaceArchiveException>(() => host.Dispatcher.DispatchAsync(Claim(Run), CancellationToken.None));
        Assert.Equal(failure, error.Failure);
        Assert.Equal(badReceipt ? 1 : 0, host.Writes);
    }

    [Fact]
    public async Task RejectsChangedEpochBeforeAnyCall()
    {
        var host = new Host("Pending");
        var claim = Claim(Run);
        await Assert.ThrowsAsync<ArgumentException>(() => host.Dispatcher.DispatchAsync(
            claim with { Workspace = claim.Workspace with { LifecycleVersion = 4 } }, CancellationToken.None));
        Assert.Equal(0, host.Reads + host.Writes);
    }

    [Fact]
    public async Task LostRunReplyIsReconciledWithoutWritingTwice()
    {
        var host = new Host("Pending") { LoseRunReply = true };
        var claim = Claim(Run);
        await Assert.ThrowsAsync<WorkspaceArchiveException>(() => host.Dispatcher.DispatchAsync(claim, CancellationToken.None));
        var result = await host.Dispatcher.DispatchAsync(claim, CancellationToken.None);
        Assert.Equal(claim.Reference, result.Reference);
        Assert.Equal(2, host.Reads);
        Assert.Equal(1, host.Writes);
    }

    [Fact]
    public async Task ExistingReceiptCannotBecomeANewSubmission()
    {
        var host = new Host("Pending");
        var claim = Claim(Run) with { Action = Submit };
        await Assert.ThrowsAsync<ArgumentException>(() => host.Dispatcher.DispatchAsync(claim, CancellationToken.None));
        Assert.Equal(0, host.Reads + host.Writes);
    }

    private sealed class Host(string status, int deny = 0, bool badState = false, bool badReceipt = false)
        : IWorkspaceRestoreAccess, IWorkspaceRestoreObserver, IWorkspaceRestoreExecutor
    {
        public WorkspaceRestoreDispatcher Dispatcher => new(this, this, this);
        public TaskCompletionSource<WorkspaceRestoreAcknowledgement>? Pending { get; init; }
        public bool LoseRunReply { get; init; }
        public int Reads { get; private set; }
        public int Writes { get; private set; }
        public int Checks { get; private set; }

        public Task RequireRestoreAsync(WorkspaceRestoreClaim claim, CancellationToken token)
        {
            if (++Checks == deny) throw new UnauthorizedAccessException();
            return Task.CompletedTask;
        }

        public Task<WorkspaceRestoreState> ObserveRestoreAsync(TerminalActor actor, WorkspaceDefinition workspace,
            WorkspaceRestoreReference restore, CancellationToken token)
        {
            Reads++;
            return Task.FromResult(new WorkspaceRestoreState(restore.TaskId, Request, badState ? Request : Submission, status));
        }

        public Task<WorkspaceRestoreAcknowledgement> ExecuteRestoreAsync(TerminalActor actor, WorkspaceDefinition workspace,
            WorkspaceRestoreReference restore, WorkspaceRestoreAction action, CancellationToken token)
        {
            Writes++;
            if (Pending is not null) return Pending.Task.WaitAsync(token);
            if (LoseRunReply && action == Run)
            {
                status = "Succeeded";
                throw new WorkspaceArchiveException(WorkspaceArchiveFailure.Unconfirmed);
            }
            return Task.FromResult(new WorkspaceRestoreAcknowledgement(restore with { RequestSha256 = Request },
                badReceipt ? Request : Submission, action));
        }
    }
}
