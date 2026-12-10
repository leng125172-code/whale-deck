using Yarp.ReverseProxy.Configuration;
using Yarp.ReverseProxy.Forwarder;

namespace WhaleDeck.MaintenanceHost;

public static class OidcPrepareProxyConfiguration
{
    public const string ClusterId = "gateway-oidc-prepare";

    public static RouteConfig[] CreateRoutes() =>
    [
        CreateRoute("internal"),
        CreateRoute("external")
    ];

    private static RouteConfig CreateRoute(string entry) => new()
    {
        RouteId = $"{ClusterId}-{entry}",
        ClusterId = ClusterId,
        Order = -50,
        Match = new RouteMatch { Path = $"/signin-oidc/{entry}/prepare", Methods = [HttpMethods.Get] },
        Transforms = [new Dictionary<string, string> { ["RequestHeaderOriginalHost"] = "true" }]
    };

    public static ClusterConfig CreateCluster() => new()
    {
        ClusterId = ClusterId,
        // The first challenge after a reboot discovers metadata and signing keys.
        // Use the bounded OIDC budget without changing the generic gateway budget.
        HttpRequest = new ForwarderRequestConfig { ActivityTimeout = TimeSpan.FromSeconds(30) },
        Destinations = new Dictionary<string, DestinationConfig>
        {
            ["gateway"] = new() { Address = "http://127.0.0.1:18080/" }
        }
    };
}
