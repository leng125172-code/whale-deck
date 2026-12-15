using WhaleDeck.Application.Sites;

namespace WhaleDeck.Api.Sites;

public sealed partial class WebsiteRenewalBackgroundService(IServiceScopeFactory scopes, WebsitePublicationWorkerPolicy settings,
    ILogger<WebsiteRenewalBackgroundService> logger) : BackgroundService
{
    [LoggerMessage(1, LogLevel.Warning, "Certificate renewal interrupted ({ErrorType})")]
    private static partial void Warn(ILogger logger, string errorType);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!settings.Enabled) return;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                if (await scope.ServiceProvider.GetRequiredService<WebsiteAcmeRenewals>().ProcessNextAsync(stoppingToken))
                    continue;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception error) { Warn(logger, error.GetType().Name); }
            await Task.Delay(TimeSpan.FromMinutes(1), stoppingToken);
        }
    }
}
