using WhaleDeck.Application.Sites;

namespace WhaleDeck.UnitTests.Application;

public sealed class StaticSiteRuntimePlanTests
{
    private static readonly string[] HostAddresses = ["127.0.0.1", "127.0.0.2", "::1"];
    [Fact]
    public void DistinctHostAddressesAndFamiliesWithTheSamePortHaveDistinctContainerSockets()
    {
        var sites = HostAddresses.Select((address, index) =>
            new StaticSiteDefinition(new Guid(index + 1, 0, 0, new byte[8]), [new(address, 8081)], ["same.example"])).ToArray();
        var plan = StaticSiteRuntimePlan.Create(StaticSiteConfiguration.Create(sites, []));
        Assert.Equal([20000, 20001, 20002], plan.Bindings.Select(binding => binding.ContainerPort));
        Assert.All(plan.ContainerConfiguration.Sites, site => Assert.Equal("0.0.0.0", Assert.Single(site.Listeners).Address));
        Assert.DoesNotContain("127.0.0.2", plan.Include, StringComparison.Ordinal);
        Assert.Equal(3, plan.ContainerConfiguration.Sites.SelectMany(site => site.Listeners).Distinct().Count());
        Assert.Contains(plan.Generation, plan.Include, StringComparison.Ordinal);
        Assert.Equal(plan.Generation, StaticSiteRuntimePlan.Create(StaticSiteConfiguration.Create(sites.Reverse().ToArray(), [])).Generation);
    }

    [Fact]
    public void RemovedSocketsRetainTheirAllocationAndTheLastSiteCanBeRemoved()
    {
        var config = StaticSiteConfiguration.Create([new(Guid.NewGuid(), [new("127.0.0.1", 8081)], ["one.example"])], []);
        var first = StaticSiteRuntimePlan.Create(config);
        var empty = StaticSiteRuntimePlan.Create(StaticSiteConfiguration.Create([], []), first);
        Assert.Equal(first.Bindings, empty.Bindings);
        Assert.Equal(first.TopologySha256, empty.TopologySha256);
        Assert.NotEqual(first.Generation, empty.Generation);
        Assert.Empty(empty.ContainerConfiguration.Sites);
        Assert.Equal(first.Generation, StaticSiteRuntimePlan.Create(config, empty).Generation);
        Assert.Throws<ArgumentException>(() => StaticSiteRuntimePlan.Create(
            StaticSiteConfiguration.Create([new(Guid.NewGuid(), [new("127.0.0.1", 8082)], ["two.example"])], []), first));
    }

    [Fact]
    public void RuntimeLimitsBoundMappingsAndReadinessWork()
    {
        var many = Enumerable.Range(0, 129).Select(index => new StaticSiteDefinition(Guid.NewGuid(),
            [new("127.0.0.1", 10000 + index)], ["same.example"])).ToArray();
        Assert.Throws<ArgumentException>(() => StaticSiteRuntimePlan.Create(StaticSiteConfiguration.Create(many, [])));
        many = Enumerable.Range(0, 257).Select(index => new StaticSiteDefinition(Guid.NewGuid(),
            [new("127.0.0.1", 8081)], [$"site-{index}.example"])).ToArray();
        Assert.Throws<ArgumentException>(() => StaticSiteRuntimePlan.Create(StaticSiteConfiguration.Create(many, [])));
    }

    [Theory]
    [InlineData("bad; return 200;")]
    [InlineData("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
    [InlineData("")]
    public void AGenerationCannotInjectNginxDirectives(string value) => Assert.Throws<ArgumentException>(() =>
        StaticSiteNginxConfiguration.Render(StaticSiteConfiguration.Create([], []), value));
}
