using WhaleDeck.MaintenanceHost;

namespace WhaleDeck.UnitTests.Maintenance;

public sealed class OidcCallbackProxyConfigurationTests
{
    [Fact]
    public void OnlyTheTwoOidcFormPostsUseTheCallbackCluster()
    {
        var routes = OidcCallbackProxyConfiguration.CreateRoutes();
        Assert.Collection(routes,
            route => Assert.Equal("/signin-oidc/internal", route.Match.Path),
            route => Assert.Equal("/signin-oidc/external", route.Match.Path));
        Assert.All(routes, route =>
        {
            Assert.Equal(OidcCallbackProxyConfiguration.ClusterId, route.ClusterId);
            Assert.Equal("POST", Assert.Single(route.Match.Methods!));
            Assert.Equal("true", Assert.Single(route.Transforms!)["RequestHeaderOriginalHost"]);
            Assert.InRange(route.Order!.Value, -99, -1);
        });
    }

    [Fact]
    public void CallbackAllowsTokenExchangeAndUserInfoWithABoundedLoopbackDestination()
    {
        var cluster = OidcCallbackProxyConfiguration.CreateCluster();
        Assert.Equal(OidcCallbackProxyConfiguration.ClusterId, cluster.ClusterId);
        Assert.Equal(TimeSpan.FromSeconds(30), cluster.HttpRequest!.ActivityTimeout);
        Assert.Equal("http://127.0.0.1:18080/", Assert.Single(cluster.Destinations!).Value.Address);
        Assert.Equal(TimeSpan.FromSeconds(2), LivenessProxyConfiguration.CreateCluster().HttpRequest!.ActivityTimeout);
    }
}
