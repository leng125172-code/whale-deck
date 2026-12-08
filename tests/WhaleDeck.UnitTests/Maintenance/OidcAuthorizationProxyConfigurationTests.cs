using WhaleDeck.MaintenanceHost;

namespace WhaleDeck.UnitTests.Maintenance;

public sealed class OidcAuthorizationProxyConfigurationTests
{
    [Fact]
    public void OnlyTheIdentityListenerAuthorizationGetUsesTheBoundedIdentityCluster()
    {
        var route = OidcAuthorizationProxyConfiguration.CreateRoute();
        var cluster = OidcAuthorizationProxyConfiguration.CreateCluster();

        Assert.Equal(cluster.ClusterId, route.ClusterId);
        Assert.Equal("/application/o/authorize/", route.Match.Path);
        Assert.Equal("*:8081", Assert.Single(route.Match.Hosts!));
        Assert.Equal("GET", Assert.Single(route.Match.Methods!));
        Assert.True(route.Order < -100);
        Assert.Equal("true", Assert.Single(route.Transforms!)["RequestHeaderOriginalHost"]);
        Assert.Equal("http://127.0.0.1:18081/", Assert.Single(cluster.Destinations!).Value.Address);
        Assert.Equal(TimeSpan.FromSeconds(30), cluster.HttpRequest!.ActivityTimeout);
        Assert.Equal(TimeSpan.FromSeconds(2), LivenessProxyConfiguration.CreateCluster().HttpRequest!.ActivityTimeout);
    }
}
