using WhaleDeck.Application.Sites;

namespace WhaleDeck.Worker;

public sealed class WebsiteDeliveryRetentionWorker(IServiceScopeFactory scopes, TimeProvider clock,
    ILogger<WebsiteDeliveryRetentionWorker> logger) : BackgroundService
{
    private static readonly Action<ILogger, Exception?> RetentionFailed = LoggerMessage.Define(LogLevel.Warning,
        new EventId(1841), "Website certificate delivery retention failed.");
    public async Task<int> RetireOnceAsync(CancellationToken token)
    {
        using var scope = scopes.CreateScope();
        var retention = scope.ServiceProvider.GetRequiredService<IWebsitePublicationDeliveryRetention>();
        var total = 0;
        for (var batch = 0; batch < 16; batch++)
        {
            token.ThrowIfCancellationRequested();
            var count = await retention.RetireAsync(256, token);
            if (count is < 0 or > 256) throw new InvalidOperationException("WEBSITE_DELIVERY_RETENTION_RESULT_INVALID");
            total += count;
            if (count < 256) break;
        }
        return total;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try { _ = await RetireOnceAsync(stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception)
            { RetentionFailed(logger, null); }
            try { await Task.Delay(TimeSpan.FromMinutes(1), clock, stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
        }
    }
}
