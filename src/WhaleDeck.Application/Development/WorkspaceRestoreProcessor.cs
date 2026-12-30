namespace WhaleDeck.Application.Development;

public sealed class WorkspaceRestoreInterruptedException() : InvalidOperationException("WORKSPACE_RESTORE_INTERRUPTED");

public sealed class WorkspaceRestoreProcessor(IWorkspaceRestoreStore store, WorkspaceRestoreDispatcher dispatcher,
    TimeProvider clock)
{
    public async Task TickAsync(Func<WorkspaceRestoreLease, CancellationToken, Task<bool>> renew, CancellationToken token)
    {
        var lease = await store.ClaimAsync(token);
        if (lease is null) return;
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token);
        lifetime.CancelAfter(TimeSpan.FromMinutes(124));
        WorkspaceRestoreDelay delay;
        try
        {
            var receipt = await ExecuteAsync(lease, renew, lifetime);
            token.ThrowIfCancellationRequested();
            await store.RecordAsync(lease, receipt, token);
            return;
        }
        catch (Exception error) when (!token.IsCancellationRequested &&
            error is UnauthorizedAccessException or KeyNotFoundException or WorkspaceArchiveException or
                InvalidOperationException or OperationCanceledException or ArgumentException)
        {
            delay = error switch
            {
                UnauthorizedAccessException or KeyNotFoundException => WorkspaceRestoreDelay.AuthorizationRequired,
                WorkspaceRestoreInterruptedException => WorkspaceRestoreDelay.Interrupted,
                WorkspaceArchiveException { Failure: WorkspaceArchiveFailure.Unsupported } => WorkspaceRestoreDelay.Unsupported,
                WorkspaceArchiveException { Failure: WorkspaceArchiveFailure.Integrity } or InvalidOperationException or
                    ArgumentException => WorkspaceRestoreDelay.Integrity,
                _ => WorkspaceRestoreDelay.Retry
            };
        }
        await store.DeferAsync(lease, delay, token);
    }

    private async Task<WorkspaceRestoreAcknowledgement> ExecuteAsync(WorkspaceRestoreLease lease,
        Func<WorkspaceRestoreLease, CancellationToken, Task<bool>> renew, CancellationTokenSource lifetime)
    {
        var work = dispatcher.DispatchAsync(lease.Claim, lifetime.Token);
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(25), clock);
        try
        {
            while (!work.IsCompleted)
            {
                var tick = timer.WaitForNextTickAsync(lifetime.Token).AsTask();
                if (await Task.WhenAny(work, tick) == work) break;
                await tick;
                using var check = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
                check.CancelAfter(TimeSpan.FromSeconds(20));
                if (!await renew(lease, check.Token))
                    throw new OperationCanceledException("WORKSPACE_RESTORE_LEASE_LOST", lifetime.Token);
            }
        }
        catch
        {
            await lifetime.CancelAsync();
            await ((Task)work).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            throw;
        }
        return await work;
    }
}
