using WhaleDeck.Application.Development;

namespace WhaleDeck.Worker;

public sealed partial class WorkspaceRestoreWorker(IServiceScopeFactory scopes, ILogger<WorkspaceRestoreWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
        var nextWarning = DateTimeOffset.MinValue;
        do
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<WorkspaceRestoreProcessor>().TickAsync(RenewAsync, stoppingToken);
            }
            catch (Exception) when (!stoppingToken.IsCancellationRequested)
            {
                if (DateTimeOffset.UtcNow < nextWarning) continue;
                Deferred(logger); nextWarning = DateTimeOffset.UtcNow.AddMinutes(1);
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private async Task<bool> RenewAsync(WorkspaceRestoreLease lease, CancellationToken token)
    {
        // The long-running RPC owns a different scoped DbContext.
        await using var scope = scopes.CreateAsyncScope();
        var services = scope.ServiceProvider;
        await services.GetRequiredService<IWorkspaceRestoreAccess>().RequireRestoreAsync(lease.Claim, token);
        return await services.GetRequiredService<IWorkspaceRestoreStore>().RenewAsync(lease, token);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Workspace restore deferred with code WORKSPACE_RESTORE_WORKER_UNAVAILABLE")]
    private static partial void Deferred(ILogger logger);
}
