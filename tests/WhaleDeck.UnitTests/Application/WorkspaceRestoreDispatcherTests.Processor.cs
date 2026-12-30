using WhaleDeck.Application.Development;
using WhaleDeck.Application.Models;
using static WhaleDeck.Application.Development.WorkspaceRestoreAction;

namespace WhaleDeck.UnitTests.Application;

public sealed partial class WorkspaceRestoreDispatcherTests
{
    [Theory]
    [InlineData("Pending", 0, false, null)]
    [InlineData("Succeeded", 0, false, null)]
    [InlineData("Interrupted", 0, false, WorkspaceRestoreDelay.Interrupted)]
    [InlineData("Running", 0, false, WorkspaceRestoreDelay.Retry)]
    [InlineData("Pending", 1, false, WorkspaceRestoreDelay.AuthorizationRequired)]
    [InlineData("Pending", 3, false, WorkspaceRestoreDelay.AuthorizationRequired)]
    [InlineData("Pending", 0, true, WorkspaceRestoreDelay.Integrity)]
    public async Task WorkerOnlySettlesConfirmedOperations(string status, int deny, bool corrupt, WorkspaceRestoreDelay? expected)
    {
        var host = new Host(status, deny, badReceipt: corrupt);
        var store = new Store();
        var processor = new WorkspaceRestoreProcessor(store, host.Dispatcher, TimeProvider.System);
        await processor.TickAsync(store.RenewAsync, CancellationToken.None);
        Assert.Equal(expected, store.Delay);
        Assert.Equal(expected is null, store.Receipt is not null);
        if (status is "Interrupted" or "Succeeded" or "Running") Assert.Equal(0, host.Writes);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task RenewalRequiresCurrentAccessAndOwnership(bool owned, bool revoked)
    {
        var host = new Host("Pending") { Pending = new(TaskCreationOptions.RunContinuationsAsynchronously) };
        var store = new Store();
        using var clock = new FileUploadLeaseTests.StepClock();
        var processor = new WorkspaceRestoreProcessor(store, host.Dispatcher, clock);
        var work = processor.TickAsync((lease, _) =>
        {
            Assert.Equal(store.Current, lease);
            if (revoked) throw new UnauthorizedAccessException();
            if (owned) host.Pending.SetResult(new(lease.Claim.Reference, Submission, Run));
            return Task.FromResult(owned);
        }, CancellationToken.None);
        await clock.AdvanceAsync();
        await work.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(1, host.Writes);
        Assert.Equal(owned, store.Receipt is not null);
        if (!owned) Assert.Equal(revoked ? WorkspaceRestoreDelay.AuthorizationRequired : WorkspaceRestoreDelay.Retry, store.Delay);
    }

    [Fact]
    public async Task ShutdownLeavesOutstandingLeaseForTakeover()
    {
        using var stop = new CancellationTokenSource();
        var host = new Host("Pending") { Pending = new(TaskCreationOptions.RunContinuationsAsynchronously) };
        var store = new Store();
        var processor = new WorkspaceRestoreProcessor(store, host.Dispatcher, TimeProvider.System);
        var work = processor.TickAsync(store.RenewAsync, stop.Token);
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => work);
        Assert.Null(store.Delay);
        Assert.Null(store.Receipt);
    }

    private sealed class Store : IWorkspaceRestoreStore
    {
        public WorkspaceRestoreLease Current { get; } = new(Guid.NewGuid(), Claim(Run));
        public WorkspaceRestoreAcknowledgement? Receipt { get; private set; }
        public WorkspaceRestoreDelay? Delay { get; private set; }

        public Task<WorkspaceRestoreView> BeginAsync(TerminalActor actor, WorkspaceDefinition workspace, Guid archiveId,
            Guid key, CancellationToken token) => throw new NotSupportedException();

        public Task<WorkspaceRestoreView?> FindAsync(Guid workspaceId, Guid archiveId, Guid? taskId,
            CancellationToken token) => throw new NotSupportedException();
        public Task<WorkspaceRestoreView> ControlAsync(TerminalActor actor, WorkspaceDefinition workspace, Guid archiveId,
            Guid taskId, WorkspaceRestoreControl control, CancellationToken token) => throw new NotSupportedException();
        public Task<WorkspaceRestoreLease?> ClaimAsync(CancellationToken token) => Task.FromResult<WorkspaceRestoreLease?>(Current);
        public Task<bool> RenewAsync(WorkspaceRestoreLease lease, CancellationToken token) => throw new NotSupportedException();

        public Task<bool> RecordAsync(WorkspaceRestoreLease lease, WorkspaceRestoreAcknowledgement receipt, CancellationToken token)
        {
            Assert.Equal(Current, lease);
            Assert.Null(Delay);
            Receipt = receipt;
            return Task.FromResult(true);
        }

        public Task<bool> DeferAsync(WorkspaceRestoreLease lease, WorkspaceRestoreDelay reason, CancellationToken token)
        {
            Assert.Equal(Current, lease);
            Assert.Null(Receipt);
            Delay = reason;
            return Task.FromResult(true);
        }
    }
}
