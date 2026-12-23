using WhaleDeck.MaintenanceHost;

namespace WhaleDeck.UnitTests.Maintenance;

public sealed class CatalogProxyConfigurationTests
{
    [Fact]
    public void OnlyCatalogGetAndImageCheckPostUseTheLongerDeadline()
    {
        var cluster = CatalogProxyConfiguration.CreateCluster();
        Assert.Equal(TimeSpan.FromSeconds(35), cluster.HttpRequest!.ActivityTimeout);
        Assert.Equal("http://127.0.0.1:18080/", Assert.Single(cluster.Destinations!).Value.Address);
        var routes = CatalogProxyConfiguration.CreateRoutes();
        Assert.Equal(2, routes.Length);
        Assert.Equal(2, routes.Select(route => route.RouteId).Distinct().Count());
        Assert.All(routes, route =>
        {
            Assert.Equal(cluster.ClusterId, route.ClusterId);
            Assert.Equal(-50, route.Order);
            Assert.Equal("true", Assert.Single(route.Transforms!)["RequestHeaderOriginalHost"]);
        });
        var matches = routes.Select(route => (route.Match.Path, Assert.Single(route.Match.Methods!))).ToArray();
        Assert.Contains(("/api/v1/development/workspaces/catalog", "GET"), matches);
        Assert.Contains(("/api/v1/images/check-update", "POST"), matches);
    }
}
