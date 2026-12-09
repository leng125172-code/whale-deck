using Yarp.ReverseProxy.Configuration;
using Yarp.ReverseProxy.Forwarder;

namespace WhaleDeck.MaintenanceHost;

public static class TavernApiProxyConfiguration
{
    public const string ClusterId = "gateway-tavern-api";
    public const string ArchiveClusterId = "gateway-tavern-chat-archive";

    public static RouteConfig[] CreateRoutes() =>
    [
        Route("tavern-business", "/api/v1/tavern/{**remainder}"),
        Route("tavern-conversations", "/api/v1/ai/conversations/{**remainder}"),
        new RouteConfig
        {
            RouteId = ArchiveClusterId, ClusterId = ArchiveClusterId, Order = -50,
            Match = new RouteMatch
            {
                Path = "/api/v1/ai/conversations/{id:length(36):guid}/archive.jsonl",
                Methods = ["GET", "PUT"]
            },
            MaxRequestBodySize = 16 * 1024 * 1024,
            Transforms = OriginalHost()
        }
    ];

    public static ClusterConfig CreateCluster() => Cluster(ClusterId, 35);
    public static ClusterConfig CreateArchiveCluster() => Cluster(ArchiveClusterId, 125);

    private static RouteConfig Route(string id, string path) => new()
    {
        RouteId = id,
        ClusterId = ClusterId,
        Order = -20,
        Match = new RouteMatch { Path = path, Methods = ["GET", "HEAD", "POST", "PUT", "DELETE"] },
        Transforms = OriginalHost()
    };

    private static ClusterConfig Cluster(string id, int seconds) => new()
    {
        ClusterId = id,
        HttpRequest = new ForwarderRequestConfig { ActivityTimeout = TimeSpan.FromSeconds(seconds) },
        Destinations = new Dictionary<string, DestinationConfig> { ["gateway"] = new() { Address = "http://127.0.0.1:18080/" } }
    };

    private static IReadOnlyList<IReadOnlyDictionary<string, string>> OriginalHost() =>
        [new Dictionary<string, string> { ["RequestHeaderOriginalHost"] = "true" }];
}
