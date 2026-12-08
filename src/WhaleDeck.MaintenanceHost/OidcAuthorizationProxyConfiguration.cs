using Yarp.ReverseProxy.Configuration;
using Yarp.ReverseProxy.Forwarder;

namespace WhaleDeck.MaintenanceHost;

public static class OidcAuthorizationProxyConfiguration
{
    public const string ClusterId = "authentik-oidc-authorization";

    public static RouteConfig CreateRoute() => new()
    {
        RouteId = ClusterId,
        ClusterId = ClusterId,
        Order = -101,
        Match = new RouteMatch
        {
            Hosts = ["*:8081"],
            Path = "/application/o/authorize/",
            Methods = [HttpMethods.Get]
        },
        Transforms = [new Dictionary<string, string> { ["RequestHeaderOriginalHost"] = "true" }]
    };

    public static ClusterConfig CreateCluster() => new()
    {
        ClusterId = ClusterId,
        HttpRequest = new ForwarderRequestConfig { ActivityTimeout = TimeSpan.FromSeconds(30) },
        Destinations = new Dictionary<string, DestinationConfig>
        {
            ["authentik"] = new() { Address = "http://127.0.0.1:18081/" }
        }
    };
}
