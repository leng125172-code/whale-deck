using Yarp.ReverseProxy.Configuration;
using Yarp.ReverseProxy.Forwarder;

namespace WhaleDeck.MaintenanceHost;

public static class CatalogProxyConfiguration
{
    public const string ClusterId = "catalog-queries";
    public const string WorkspacePath = "/api/v1/development/workspaces/catalog";
    public const string ImagePath = "/api/v1/images/check-update";

    public static RouteConfig[] CreateRoutes() =>
    [
        Query("workspace-catalog", WorkspacePath, "GET"),
        Query("image-update-check", ImagePath, "POST")
    ];

    private static RouteConfig Query(string name, string path, string method) => new()
    {
        RouteId = name,
        ClusterId = ClusterId,
        Order = -50,
        Match = new() { Path = path, Methods = [method] },
        Transforms = [new Dictionary<string, string> { ["RequestHeaderOriginalHost"] = "true" }]
    };

    // Registry checks can wait 25s. A cold workspace lookup revalidates the caller's identity.
    public static ClusterConfig CreateCluster() => new()
    {
        ClusterId = ClusterId,
        HttpRequest = new ForwarderRequestConfig { ActivityTimeout = TimeSpan.FromSeconds(35) },
        Destinations = new Dictionary<string, DestinationConfig>
        {
            ["gateway"] = new() { Address = "http://127.0.0.1:18080/" }
        }
    };
}
