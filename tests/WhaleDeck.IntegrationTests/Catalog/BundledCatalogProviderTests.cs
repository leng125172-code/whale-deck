using System.Reflection;
using System.Text.Json;
using Grpc.Core;
using WhaleDeck.Application.Abstractions;
using WhaleDeck.Application.Models;
using WhaleDeck.Contracts.Applications;
using WhaleDeck.Infrastructure.Catalog;

namespace WhaleDeck.IntegrationTests.Catalog;

public sealed class BundledCatalogProviderTests
{
    [Fact]
    public async Task LocalEntryPrecedesOfflineRemoteFallbackAndCannotBeReplacedByRemoteIdCollision()
    {
        var (provider, proxy) = Create();
        var result = await provider.GetPopularAsync(default);
        Assert.True(result.IsStale);
        var purchase = Assert.Single(result.Applications, item => item.Id == BundledApplications.Purchase.Id);
        Assert.Same(purchase, result.Applications.First());
        Assert.Equal("bundled", purchase.Source);
        Assert.Equal(BundledApplications.Purchase.Image, purchase.Image);
        Assert.True(purchase.Available);
        Assert.Equal("/var/lib/purchase-list-generator", purchase.PersistentDataTarget);
        Assert.Equal(1, proxy.Inspections);
        Assert.False(proxy.PullRequested);
        Assert.DoesNotContain("DO_NOT_RETURN_THIS", JsonSerializer.Serialize(result));
        Assert.DoesNotContain("synthetic diagnostic", JsonSerializer.Serialize(result));
    }

    [Theory]
    [InlineData(StatusCode.NotFound)]
    [InlineData(StatusCode.Unavailable)]
    public async Task MissingImageOrUnavailableAgentKeepsAnExplicitlyUnavailableLocalEntry(StatusCode error)
    {
        var (provider, proxy) = Create(); proxy.Error = error;
        var item = (await provider.GetPopularAsync(default)).Applications.First();
        Assert.False(item.Available);
        Assert.False(string.IsNullOrWhiteSpace(item.UnavailableReason));
        Assert.Equal(BundledApplications.Purchase.Image, item.Image);
        Assert.False(proxy.PullRequested);
    }

    [Fact]
    public async Task AnImportedForeignArchitectureDoesNotBecomeAnInstallableNativeTemplate()
    {
        var (provider, proxy) = Create(); proxy.NativePlatform = false;
        Assert.False((await provider.GetPopularAsync(default)).Applications.First().Available);
    }

    [Fact]
    public async Task CustomInstanceNameStillMarksItsBundledTemplateInstalled()
    {
        var (provider, proxy) = Create();
        proxy.Resources = [new("application:purchase-team", "采购团队", "ComposeApplication", "Running", "fixed", false,
            new Dictionary<string, string> { ["bundledApplicationId"] = BundledApplications.Purchase.Id })];
        var item = (await provider.GetPopularAsync(default)).Applications.First();
        Assert.True(item.Installed); Assert.Equal("Running", item.State);
    }

    private static (BundledCatalogProvider Provider, CatalogAgentProxy Proxy) Create()
    {
        var gateway = DispatchProxy.Create<IAgentGateway, CatalogAgentProxy>();
        return (new(new OfflineRemote(), gateway), (CatalogAgentProxy)gateway);
    }

    private sealed class OfflineRemote : ICatalogProvider
    {
        public Task<CatalogResultDto> GetPopularAsync(CancellationToken cancellationToken) => Task.FromResult(
            new CatalogResultDto([new(BundledApplications.Purchase.Id, "remote collision", "remote", "other:latest", "latest", null, false, null),
                new("demo", "Demo", "remote fallback", "demo:latest", "latest", null, false, null)], DateTimeOffset.UtcNow, true));
    }

    public class CatalogAgentProxy : DispatchProxy
    {
        public StatusCode? Error { get; set; }
        public bool NativePlatform { get; set; } = true;
        public int Inspections { get; private set; }
        public bool PullRequested { get; private set; }
        public IReadOnlyCollection<ManagedResourceDto> Resources { get; set; } = [];
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod?.Name == nameof(IAgentGateway.InspectApplicationImageAsync))
            {
                Inspections++; PullRequested |= (bool)args![1]!;
                Assert.Equal(BundledApplications.Purchase.Image, args[0]);
                if (Error is { } error) return Task.FromException<ApplicationImageMetadataDto>(new RpcException(new Status(error, "synthetic diagnostic must not leak")));
                var image = BundledApplications.Purchase.Image;
                return Task.FromResult(new ApplicationImageMetadataDto(image, image, ["DO_NOT_RETURN_THIS=synthetic"], [], [], [], [],
                    new Dictionary<string, string>(), "linux", "amd64", NativePlatform));
            }
            if (targetMethod?.Name == nameof(IAgentGateway.ListResourcesAsync)) return Task.FromResult(Resources);
            throw new InvalidOperationException("Catalog lookup must not issue mutation or pull calls.");
        }
    }
}
