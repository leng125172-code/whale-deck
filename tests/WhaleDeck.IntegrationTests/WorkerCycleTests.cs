using WhaleDeck.Worker;

namespace WhaleDeck.IntegrationTests;

public sealed class WorkerCycleTests
{
    [Fact]
    public async Task SlowWriteIsReportedOnceAndIsNeverAbandonedOrRepeated()
    {
        var cycle = new WorkerCycle { Stage = "DispatchOutbox" };
        var warning = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var warnings = 0;
        var task = cycle.ObserveAsync(() =>
        {
            calls++;
            return release.Task;
        }, stage =>
        {
            Interlocked.Increment(ref warnings);
            warning.TrySetResult(stage);
        }, TimeSpan.FromMilliseconds(20));

        try
        {
            Assert.Equal("DispatchOutbox", await warning.Task.WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.False(task.IsCompleted);
        }
        finally { release.TrySetResult(); }
        await task;
        Assert.Equal(1, calls);
        Assert.Equal(1, warnings);
    }

    [Fact]
    public async Task ReadDeadlineCancelsTheRequestAndAllowsANewCycle()
    {
        var cycle = new WorkerCycle { AgentReadLimit = TimeSpan.FromMilliseconds(20) };
        CancellationToken observed = default;
        var timeout = await Assert.ThrowsAsync<TimeoutException>(() =>
            cycle.ReadAsync("ReadContainers", async token =>
            {
                observed = token;
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
                return 1;
            }, default).WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.True(observed.IsCancellationRequested);
        Assert.Equal("Agent read timed out.", timeout.Message);
        Assert.Equal("ReadContainers", cycle.Stage);
        Assert.Equal(2, await cycle.ReadAsync("ReadContainers", _ => Task.FromResult(2), default));
    }

    [Fact]
    public async Task LateReadCannotOverwriteTheLastGoodSnapshot()
    {
        var cycle = new WorkerCycle { AgentReadLimit = TimeSpan.FromMilliseconds(20) };
        var failed = await Assert.ThrowsAsync<TimeoutException>(() =>
            cycle.ReadAsync("ReadContainerUsage", async token =>
            {
                var cancellation = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                using var registration = token.Register(() => cancellation.TrySetResult());
                await cancellation.Task.WaitAsync(TimeSpan.FromSeconds(5), CancellationToken.None);
                return "late";
            }, default));
        Assert.Equal("Agent read timed out.", failed.Message);
    }

    [Fact]
    public async Task ShutdownDoesNotStartAReadOrReportATimeout()
    {
        using var shutdown = new CancellationTokenSource();
        var cycle = new WorkerCycle();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            cycle.ReadAsync("ReadDockerEvents", token =>
            {
                shutdown.Cancel();
                return Task.FromCanceled<int>(token);
            }, shutdown.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            cycle.ReadAsync<int>("ReadSystemdUnits", _ => throw new InvalidOperationException(), shutdown.Token));
    }

    [Fact]
    public async Task FastFailuresRemainFailuresAndDisarmTheWarning()
    {
        var cycle = new WorkerCycle();
        var warnings = 0;
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            cycle.ObserveAsync(() => throw new InvalidOperationException(),
                _ => Interlocked.Increment(ref warnings), TimeSpan.FromMilliseconds(50)));
        await Task.Delay(100);
        Assert.Equal(0, warnings);
    }
}
