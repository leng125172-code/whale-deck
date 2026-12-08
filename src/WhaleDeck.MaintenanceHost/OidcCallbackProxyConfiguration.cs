using Yarp.ReverseProxy.Configuration;
using Yarp.ReverseProxy.Forwarder;

namespace WhaleDeck.MaintenanceHost;

public static class OidcCallbackProxyConfiguration
{
    public const string ClusterId = "gateway-oidc-callback";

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
        Match = new RouteMatch { Path = $"/signin-oidc/{entry}", Methods = [HttpMethods.Post] },
        Transforms = [new Dictionary<string, string> { ["RequestHeaderOriginalHost"] = "true" }]
    };

    public static ClusterConfig CreateCluster() => new()
    {
        ClusterId = ClusterId,
        // Code redemption and UserInfo contact Authentik before the API can reply.
        HttpRequest = new ForwarderRequestConfig { ActivityTimeout = TimeSpan.FromSeconds(30) },
        Destinations = new Dictionary<string, DestinationConfig>
        {
            ["gateway"] = new() { Address = "http://127.0.0.1:18080/" }
        }
    };
}
