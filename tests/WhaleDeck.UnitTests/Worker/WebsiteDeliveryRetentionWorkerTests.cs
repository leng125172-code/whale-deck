using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using WhaleDeck.Application.Sites;
using WhaleDeck.Worker;

namespace WhaleDeck.UnitTests.Worker;

public sealed class WebsiteDeliveryRetentionWorkerTests
{
    [Fact]
    public async Task PartialBatchesStopWithoutPollingAgain()
    {
        var retention = new Retention([256, 13]);
        using var provider = new ServiceCollection().AddSingleton<IWebsitePublicationDeliveryRetention>(retention).BuildServiceProvider();
        var worker = new WebsiteDeliveryRetentionWorker(provider.GetRequiredService<IServiceScopeFactory>(), TimeProvider.System,
            NullLogger<WebsiteDeliveryRetentionWorker>.Instance);
        Assert.Equal(269, await worker.RetireOnceAsync(default));
        Assert.Equal(2, retention.Calls);
    }

    [Fact]
    public async Task OnePassNeverExceedsSixteenBatchesEvenWhenEveryBatchIsFull()
    {
        var retention = new Retention(Enumerable.Repeat(256, 17).ToArray());
        using var provider = new ServiceCollection().AddSingleton<IWebsitePublicationDeliveryRetention>(retention).BuildServiceProvider();
        var worker = new WebsiteDeliveryRetentionWorker(provider.GetRequiredService<IServiceScopeFactory>(), TimeProvider.System,
            NullLogger<WebsiteDeliveryRetentionWorker>.Instance);
        Assert.Equal(4096, await worker.RetireOnceAsync(default)); Assert.Equal(16, retention.Calls);
    }

    [Fact]
    public async Task CancellationAndInvalidCountsCannotCreateAnUnboundedLoop()
    {
        var retention = new Retention([257]);
        using var provider = new ServiceCollection().AddSingleton<IWebsitePublicationDeliveryRetention>(retention).BuildServiceProvider();
        var worker = new WebsiteDeliveryRetentionWorker(provider.GetRequiredService<IServiceScopeFactory>(), TimeProvider.System,
            NullLogger<WebsiteDeliveryRetentionWorker>.Instance);
        await Assert.ThrowsAsync<InvalidOperationException>(() => worker.RetireOnceAsync(default));
        using var cancel = new CancellationTokenSource(); cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => worker.RetireOnceAsync(cancel.Token)); Assert.Equal(1, retention.Calls);
    }

    private sealed class Retention(int[] counts) : IWebsitePublicationDeliveryRetention
    {
        internal int Calls { get; private set; }
        public Task<int> RetireAsync(int take, CancellationToken token)
        { token.ThrowIfCancellationRequested(); Assert.Equal(256, take); return Task.FromResult(counts[Calls++]); }
    }
}
