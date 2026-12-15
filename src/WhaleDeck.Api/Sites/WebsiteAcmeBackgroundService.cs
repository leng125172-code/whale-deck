using WhaleDeck.Application.Sites;

namespace WhaleDeck.Api.Sites;

// Only the API owns the Data Protection key ring used for the ACME account and leaf keys.
public sealed partial class WebsiteAcmeBackgroundService(IServiceScopeFactory scopes, WebsitePublicationWorkerPolicy settings,
    ILogger<WebsiteAcmeBackgroundService> logger) : BackgroundService
{
    [LoggerMessage(1, LogLevel.Warning, "ACME verification interrupted ({ErrorType})")]
    private static partial void Warn(ILogger logger, string errorType);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!settings.Enabled) return;
        var nextWarning = DateTimeOffset.MinValue;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                if (await scope.ServiceProvider.GetRequiredService<WebsiteAcmeIssuance>().ProcessNextAsync(stoppingToken))
                    continue;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception error)
            {
                if (DateTimeOffset.UtcNow >= nextWarning)
                {
                    Warn(logger, error.GetType().Name);
                    nextWarning = DateTimeOffset.UtcNow.AddMinutes(1);
                }
            }
            await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
        }
    }
}
