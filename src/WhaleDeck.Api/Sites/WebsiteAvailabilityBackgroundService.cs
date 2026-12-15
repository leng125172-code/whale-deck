using WhaleDeck.Application.Sites;

namespace WhaleDeck.Api.Sites;

public sealed partial class WebsiteAvailabilityBackgroundService(IServiceScopeFactory scopes,
    WebsitePublicationWorkerPolicy settings, ILogger<WebsiteAvailabilityBackgroundService> logger) : BackgroundService
{
    [LoggerMessage(1, LogLevel.Warning, "Website monitoring interrupted ({ErrorType})")]
    private static partial void Warn(ILogger logger, string errorType);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!settings.Enabled) return;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                if (await scope.ServiceProvider.GetRequiredService<WebsiteAvailability>().ProcessNextAsync(stoppingToken))
                    continue;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception error) { Warn(logger, error.GetType().Name); }
            await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken);
        }
    }
}
