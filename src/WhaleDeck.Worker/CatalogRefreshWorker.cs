using WhaleDeck.Application.Abstractions;

namespace WhaleDeck.Worker;

/// <summary>Catalog downloads never hold up job dispatch, host metrics or management requests.</summary>
public sealed partial class CatalogRefreshWorker(IServiceScopeFactory scopes, TimeProvider time,
    ILogger<CatalogRefreshWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            DateTimeOffset? next = null;
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var refresher = scope.ServiceProvider.GetRequiredService<ICatalogRefresher>();
                next = await refresher.RefreshAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                // Do not include remote bodies, connection details or request headers in logs.
                LogUnavailable(logger, error.GetType().Name);
            }
            var delay = next - time.GetUtcNow() ?? TimeSpan.FromMinutes(5);
            await Task.Delay(TimeSpan.FromSeconds(Math.Clamp(delay.TotalSeconds, 30, 3600)), time, stoppingToken);
        }
    }

    [LoggerMessage(EventId = 2112, Level = LogLevel.Warning, Message = "Catalog refresh deferred ({FailureKind})")]
    private static partial void LogUnavailable(ILogger logger, string failureKind);
}
