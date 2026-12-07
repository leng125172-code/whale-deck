using Yarp.ReverseProxy.Configuration;
using Yarp.ReverseProxy.Forwarder;

namespace WhaleDeck.MaintenanceHost;

public static class LivenessProxyConfiguration
{
    public const string ClusterId = "gateway-liveness";

    public static RouteConfig CreateRoute() => new()
    {
        RouteId = ClusterId,
        ClusterId = ClusterId,
        Match = new RouteMatch { Path = "/health/live", Methods = [HttpMethods.Get, HttpMethods.Head] },
        Transforms = [new Dictionary<string, string> { ["RequestHeaderOriginalHost"] = "true" }]
    };

    public static ClusterConfig CreateCluster() => new()
    {
        ClusterId = ClusterId,
        HttpRequest = new ForwarderRequestConfig { ActivityTimeout = TimeSpan.FromSeconds(2) },
        Destinations = new Dictionary<string, DestinationConfig>
        {
            ["gateway"] = new() { Address = "http://127.0.0.1:18080/" }
        }
    };
}
