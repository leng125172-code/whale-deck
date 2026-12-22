using Yarp.ReverseProxy.Configuration;
using Yarp.ReverseProxy.Forwarder;

namespace WhaleDeck.MaintenanceHost;

public static class JobReadProxyConfiguration
{
    public const string ClusterId = "job-read";

    public static RouteConfig[] CreateRoutes() =>
    [
        Read("list", "/api/v1/jobs"),
        Read("detail", "/api/v1/jobs/{id:guid}"),
        Read("events", "/api/v1/jobs/{id:guid}/events")
    ];

    private static RouteConfig Read(string name, string path) => new()
    {
        RouteId = $"job-read-{name}",
        ClusterId = ClusterId,
        Order = -50,
        Match = new RouteMatch { Path = path, Methods = ["GET"] },
        Transforms = [new Dictionary<string, string> { ["RequestHeaderOriginalHost"] = "true" }]
    };

    public static ClusterConfig CreateCluster() => new()
    {
        ClusterId = ClusterId,
        // Allow a cold database read before the first event. SSE activity resets this timer.
        HttpRequest = new ForwarderRequestConfig { ActivityTimeout = TimeSpan.FromSeconds(35) },
        Destinations = new Dictionary<string, DestinationConfig>
        {
            ["gateway"] = new() { Address = "http://127.0.0.1:18080/" }
        }
    };
}
