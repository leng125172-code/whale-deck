using Yarp.ReverseProxy.Configuration;
using Yarp.ReverseProxy.Forwarder;

namespace WhaleDeck.MaintenanceHost;

public static class TavernCardProxyConfiguration
{
    public static RouteConfig[] CreateRoutes() =>
        [Route("card", 2 * 1024 * 1024), Route("card.png", 12 * 1024 * 1024), Route("card-link", 8192, link: true),
            Route("card.charx", 24 * 1024 * 1024), Route("avatar.png", 8 * 1024 * 1024, allowDelete: true),
            Route("avatar.png", 8 * 1024 * 1024, allowDelete: true, resource: "personas")];

    private static RouteConfig Route(string suffix, long maximumBytes, bool link = false, bool allowDelete = false,
        string resource = "characters") => new()
        {
            RouteId = "tavern-" + (resource == "characters" ? "" : "persona-") + suffix,
            ClusterId = link ? "tavern-card-link" : "tavern-card-transfer",
            Order = -50,
            Match = new RouteMatch
            {
                Path = "/api/v1/tavern/" + resource + "/{id:length(36):guid}/" + suffix,
                Methods = link ? ["PUT"] : allowDelete ? ["GET", "PUT", "DELETE"] : ["GET", "PUT"]
            },
            MaxRequestBodySize = maximumBytes,
            Transforms = [new Dictionary<string, string> { ["RequestHeaderOriginalHost"] = "true" }]
        };

    public static ClusterConfig CreateCluster() => Cluster("tavern-card-transfer", 35);

    public static ClusterConfig CreateLinkCluster() => Cluster("tavern-card-link", 55);

    private static ClusterConfig Cluster(string id, int seconds) => new()
    {
        ClusterId = id,
        HttpRequest = new ForwarderRequestConfig { ActivityTimeout = TimeSpan.FromSeconds(seconds) },
        Destinations = new Dictionary<string, DestinationConfig> { ["gateway"] = new() { Address = "http://127.0.0.1:18080/" } }
    };
}
