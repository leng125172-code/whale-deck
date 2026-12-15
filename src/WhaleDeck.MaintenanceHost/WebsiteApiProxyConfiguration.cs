using Yarp.ReverseProxy.Configuration;
using Yarp.ReverseProxy.Forwarder;

namespace WhaleDeck.MaintenanceHost;

public static class WebsiteApiProxyConfiguration
{
    public const string ClusterId = "gateway-websites";
    public const string AcmeLookup = "gateway-website-acme-lookup";
    public const string AcmeOrder = "gateway-website-acme-order";
    private const string Websites = "/api/v1/websites";
    private const string Acme = Websites + "/certificates/acme/";
    private const string Order = Acme + "{id:length(36):guid}/";

    public static RouteConfig[] CreateRoutes() =>
    [
        new RouteConfig
        {
            RouteId = ClusterId,
            ClusterId = ClusterId,
            Order = -20,
            Match = new() { Path = Websites + "/{**remainder}", Methods = ["GET", "HEAD", "POST", "PUT"] },
            Transforms = OriginalHost()
        },
        AcmePost("directory", AcmeLookup, Acme + "directory"),
        AcmePost("review", AcmeLookup, Order + "review"),
        AcmePost("submit", AcmeOrder, Order + "submit"),
        AcmePost("complete", AcmeOrder, Order + "complete")
    ];

    // Activity limits cover silence while upstream work is in progress, not retries.
    // Keep long certificate authority operations separate from ordinary website calls.
    public static ClusterConfig[] CreateClusters() =>
        [Cluster(ClusterId, 35), Cluster(AcmeLookup, 75), Cluster(AcmeOrder, 660)];

    private static RouteConfig AcmePost(string name, string cluster, string path) => new()
    {
        RouteId = "website-acme-" + name,
        ClusterId = cluster,
        Order = -50,
        Match = new() { Path = path, Methods = ["POST"] },
        MaxRequestBodySize = 8192,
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
