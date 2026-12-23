using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Serilog;
using Serilog.Formatting.Json;
using WhaleDeck.MaintenanceHost;

if (WhaleDeck.Contracts.BuildIdentity.TryPrint(args, typeof(Program).Assembly)) return;

var builder = WebApplication.CreateBuilder(args);
MaintenanceInstanceConfiguration.AddInstanceAddresses(builder.Configuration, args);
builder.WebHost.ConfigureKestrel(options => options.Limits.MaxRequestHeadersTotalSize = 64 * 1024);
if (!MaintenanceSocketActivation.Configure(builder))
    builder.WebHost.UseUrls(builder.Configuration["Maintenance:Urls"]
        ?? "http://0.0.0.0:8080;http://0.0.0.0:8081");
builder.Host.UseSerilog((context, services, configuration) => configuration
    .ReadFrom.Configuration(context.Configuration)
    .ReadFrom.Services(services)
    .Enrich.FromLogContext()
    .WriteTo.Console(new JsonFormatter()));
// The stable maintenance proxy has no cookies or persisted protected state.
// Make that explicit so it never writes key material or emits key-repository warnings.
builder.Services.AddDataProtection().UseEphemeralDataProtectionProvider();
builder.Services.AddHttpClient("maintenance-status", client => client.Timeout = TimeSpan.FromSeconds(2))
    .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
    {
        UseProxy = false,
        AllowAutoRedirect = false,
        UseCookies = false,
        MaxConnectionsPerServer = 2,
        MaxResponseHeadersLength = 16,
        PooledConnectionLifetime = TimeSpan.FromMinutes(1),
        MaxResponseDrainSize = 1024
    });
builder.Services.AddSingleton(services => new MaintenanceStatusReader(
    services.GetRequiredService<IHttpClientFactory>().CreateClient("maintenance-status"), TimeProvider.System));

builder.Services.AddReverseProxy()
    .LoadFromMemory(
        [
            TerminalProxyConfiguration.CreateRoute(),
            FileProxyConfiguration.CreateRoute(),
            FileProxyConfiguration.BackupRoute(),
            ContainerFileProxyConfiguration.CreateRoute(),
            ContainerUploadProxyConfiguration.CreateRoute(),
            .. TavernCardProxyConfiguration.CreateRoutes(),
            .. TavernApiProxyConfiguration.CreateRoutes(),
            .. WebsiteApiProxyConfiguration.CreateRoutes(),
            MetricProxyConfiguration.CreateRoute(),
            .. JobReadProxyConfiguration.CreateRoutes(),
            .. CatalogProxyConfiguration.CreateRoutes(),
            .. ContainerAclHistoryProxyConfiguration.CreateRoutes(),
            .. ContainerRecursiveAclHistoryProxyConfiguration.CreateRoutes(),
            LivenessProxyConfiguration.CreateRoute(),
            .. OidcCallbackProxyConfiguration.CreateRoutes(),
            .. OidcPrepareProxyConfiguration.CreateRoutes(),
            OidcAuthorizationProxyConfiguration.CreateRoute(),
            new Yarp.ReverseProxy.Configuration.RouteConfig
            {
                RouteId = "authentik",
                ClusterId = "authentik",
                Order = -100,
                Match = new Yarp.ReverseProxy.Configuration.RouteMatch
                {
                    Hosts = ["*:8081"],
                    Path = "{**catch-all}"
                },
                Transforms = PreserveOriginalHost()
            },
            new Yarp.ReverseProxy.Configuration.RouteConfig
            {
                RouteId = "gateway",
                ClusterId = "gateway",
                Match = new Yarp.ReverseProxy.Configuration.RouteMatch { Path = "{**catch-all}" },
                Transforms = PreserveOriginalHost()
            }
        ],
        [
        TerminalProxyConfiguration.CreateCluster(),
        FileProxyConfiguration.CreateCluster(),
        FileProxyConfiguration.BackupCluster(),
        ContainerFileProxyConfiguration.CreateCluster(),
        ContainerUploadProxyConfiguration.CreateCluster(),
        TavernCardProxyConfiguration.CreateCluster(),
        TavernCardProxyConfiguration.CreateLinkCluster(),
        TavernApiProxyConfiguration.CreateCluster(),
        TavernApiProxyConfiguration.CreateArchiveCluster(),
        .. WebsiteApiProxyConfiguration.CreateClusters(),
        MetricProxyConfiguration.CreateCluster(),
        JobReadProxyConfiguration.CreateCluster(),
        CatalogProxyConfiguration.CreateCluster(),
        ContainerAclHistoryProxyConfiguration.CreateCluster(),
        ContainerRecursiveAclHistoryProxyConfiguration.CreateCluster(),
        LivenessProxyConfiguration.CreateCluster(),
        OidcCallbackProxyConfiguration.CreateCluster(),
        OidcPrepareProxyConfiguration.CreateCluster(),
        OidcAuthorizationProxyConfiguration.CreateCluster(),
        new Yarp.ReverseProxy.Configuration.ClusterConfig
        {
            ClusterId = "gateway",
            HttpRequest = new Yarp.ReverseProxy.Forwarder.ForwarderRequestConfig
            {
                ActivityTimeout = TimeSpan.FromSeconds(5)
            },
            Destinations = new Dictionary<string, Yarp.ReverseProxy.Configuration.DestinationConfig>
            {
                ["gateway"] = new() { Address = "http://127.0.0.1:18080/" }
            }
        },
        new Yarp.ReverseProxy.Configuration.ClusterConfig
        {
            ClusterId = "authentik",
            HttpRequest = new Yarp.ReverseProxy.Forwarder.ForwarderRequestConfig
            {
                ActivityTimeout = TimeSpan.FromSeconds(5)
            },
            Destinations = new Dictionary<string, Yarp.ReverseProxy.Configuration.DestinationConfig>
            {
                ["authentik"] = new() { Address = "http://127.0.0.1:18081/" }
            }
        }])
    .AddTransforms(context =>
    {
        OidcLogoutHost.Configure(context, builder.Configuration);
        MaintenanceUnavailableResponse.Configure(context, builder.Configuration);
    });

var app = builder.Build();
var statusPath = builder.Configuration["Maintenance:StatusPath"]
    ?? "/run/whaledeck/maintenance/status.json";
app.UseForwardedHeaders(new ForwardedHeadersOptions
{
    ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto
});
app.Use(async (context, next) =>
{
    if (!LocalEndpointPolicy.IsAllowed(context.Connection.LocalIpAddress))
    {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        return;
    }

    await next();
});
app.UseMiddleware<ForwarderFailureDiagnostics>();
app.UseStatusCodePages(async context =>
{
    if (context.HttpContext.Response.StatusCode is not (502 or 503 or 504))
    {
        return;
    }

    await MaintenanceUnavailableResponse.WritePageAsync(context.HttpContext, statusPath);
});
app.MapGet("/maintenance/status", async (MaintenanceStatusReader reader, HttpContext context) =>
{
    context.Response.Headers.CacheControl = "no-store";
    var status = await reader.ReadAsync(statusPath, context.RequestAborted);
    return Results.Json(status.Body, statusCode: status.StatusCode);
}).WithOrder(-1000);
app.MapReverseProxy();
await app.RunAsync();

static IReadOnlyList<IReadOnlyDictionary<string, string>> PreserveOriginalHost() =>
    [new Dictionary<string, string> { ["RequestHeaderOriginalHost"] = "true" }];
