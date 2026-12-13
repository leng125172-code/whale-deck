using WhaleDeck.Application.Sites;

namespace WhaleDeck.Worker;

public sealed partial class WebsitePublicationWorker(IServiceScopeFactory scopes, ILogger<WebsitePublicationWorker> logger) : BackgroundService
{
    public async Task<WebsitePublicationTick?> DispatchOnceAsync(CancellationToken token)
    {
        await using var scope = scopes.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<WebsitePublicationJobDispatcher>().TickAsync(token);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(15));
        var nextWarning = DateTimeOffset.MinValue;
        do
        {
            try { _ = await DispatchOnceAsync(stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception) when (!stoppingToken.IsCancellationRequested)
            {
                if (DateTimeOffset.UtcNow >= nextWarning) { Deferred(logger); nextWarning = DateTimeOffset.UtcNow.AddMinutes(1); }
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
    [LoggerMessage(Level = LogLevel.Warning, Message = "Website publication remains fenced with code WEBSITE_PUBLICATION_WORKER_DEFERRED")]
    private static partial void Deferred(ILogger logger);
}
