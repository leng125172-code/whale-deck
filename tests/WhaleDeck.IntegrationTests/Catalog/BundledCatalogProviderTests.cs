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
        Assert.Equal(4, proxy.Inspections);
        Assert.Equal(1, proxy.ResourceReads);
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

    [Fact]
    public async Task EachRuntimeUsesItsOwnLocalDigestAndOneMissingImageDoesNotHideTheOthers()
    {
        var (provider, proxy) = Create();
        proxy.Missing = BundledApplications.ForTemplate("bundled-packing-node")!.Image;
        proxy.Resources = [new("application:packing-team", "Team", "ComposeApplication", "Running", "fixed", false,
            new Dictionary<string, string> { ["bundledApplicationId"] = "packing-dotnet" })];
        var result = await provider.GetPopularAsync(default);
        var examples = result.Applications.Where(app => app.Source == "site-example").ToArray();
        Assert.Single(result.Applications, item => item.Id.Equals("packing-node", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(3, examples.Length);
        Assert.Equal(3, examples.Select(example => example.DefaultPorts).Distinct().Count());
        Assert.Equal(3, examples.Select(example => example.Image).Distinct().Count());
        Assert.All(examples, item =>
        {
            Assert.Equal(item.Id == "packing-dotnet", item.Installed);
            Assert.Equal(item.Id != "packing-node", item.Available);
            Assert.Equal(item.Available, item.UnavailableReason is null);
            Assert.Null(item.PersistentDataTarget);
            Assert.Equal(0.5m, item.DefaultCpus);
            Assert.Equal(192, item.DefaultMemoryMiB);
            Assert.Equal(item.Version, item.TemplateVersion);
            Assert.Equal(BundledApplications.ForTemplate(item.TemplateId)!.Image, item.Image);
        });
        Assert.Equal(1, proxy.ResourceReads);
        Assert.False(proxy.PullRequested);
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
                new("PACKING-NODE", "collision", "remote", "other:latest", "latest", null, false, null),
                new("demo", "Demo", "remote fallback", "demo:latest", "latest", null, false, null)], DateTimeOffset.UtcNow, true));
    }

    public class CatalogAgentProxy : DispatchProxy
    {
        public StatusCode? Error { get; set; }
        public bool NativePlatform { get; set; } = true;
        private int _inspections;
        public int Inspections => _inspections;
        public int ResourceReads { get; private set; }
        public string? Missing { get; set; }
        public bool PullRequested { get; private set; }
        public IReadOnlyCollection<ManagedResourceDto> Resources { get; set; } = [];
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod?.Name == nameof(IAgentGateway.InspectApplicationImageAsync))
            {
                Interlocked.Increment(ref _inspections); PullRequested |= (bool)args![1]!;
                var image = Assert.IsType<string>(args[0]);
                Assert.Contains(BundledApplications.All, entry => entry.Image == image);
                if (image == Missing) return Task.FromException<ApplicationImageMetadataDto>(
                    new RpcException(new Status(StatusCode.NotFound, "not installed")));
                if (Error is { } error) return Task.FromException<ApplicationImageMetadataDto>(new RpcException(new Status(error, "synthetic diagnostic must not leak")));
                return Task.FromResult(new ApplicationImageMetadataDto(image, image, ["DO_NOT_RETURN_THIS=synthetic"], [], [], [], [],
                    new Dictionary<string, string>(), "linux", "amd64", NativePlatform));
            }
            if (targetMethod?.Name == nameof(IAgentGateway.ListResourcesAsync))
            {
                ResourceReads++;
                return Task.FromResult(Resources);
            }
            throw new InvalidOperationException("Catalog lookup must not issue mutation or pull calls.");
        }
    }
}
