namespace WhaleDeck.Worker;

// A cycle is never abandoned. In particular, a slow write must finish before
// the worker can dispatch another batch.
internal sealed class WorkerCycle
{
    private string _stage = "Initialize";
    internal string Stage
    {
        get => Volatile.Read(ref _stage);
        set => Volatile.Write(ref _stage, value);
    }

    internal static readonly TimeSpan HeartbeatLimit = TimeSpan.FromSeconds(45);
    internal TimeSpan AgentReadLimit { get; init; } = TimeSpan.FromSeconds(20);

    internal async Task ObserveAsync(Func<Task> run, Action<string> reportSlow, TimeSpan? limit = null)
    {
        using var done = new CancellationTokenSource();
        var watch = ObserveDelayAsync(limit ?? HeartbeatLimit, reportSlow, done.Token);
        try { await run(); }
        finally
        {
            await done.CancelAsync();
            await watch;
        }
    }

    private async Task ObserveDelayAsync(TimeSpan delay, Action<string> reportSlow, CancellationToken done)
    {
        try { await Task.Delay(delay, done); }
        catch (OperationCanceledException) when (done.IsCancellationRequested) { return; }
        if (!done.IsCancellationRequested) reportSlow(Stage);
    }

    internal async Task<T> ReadAsync<T>(string stage, Func<CancellationToken, Task<T>> read,
        CancellationToken stopping)
    {
        Stage = stage;
        stopping.ThrowIfCancellationRequested();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stopping);
        deadline.CancelAfter(AgentReadLimit);
        try
        {
            var result = await read(deadline.Token);
            deadline.Token.ThrowIfCancellationRequested();
            return result;
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested && !stopping.IsCancellationRequested)
        {
            throw new TimeoutException("Agent read timed out.");
        }
    }
}
