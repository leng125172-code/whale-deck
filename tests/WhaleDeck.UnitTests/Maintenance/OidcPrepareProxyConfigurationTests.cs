using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using WhaleDeck.MaintenanceHost;
using Yarp.ReverseProxy.Configuration;

namespace WhaleDeck.UnitTests.Maintenance;

public sealed class OidcPrepareProxyConfigurationTests
{
    [Fact]
    public void OnlyTheTwoPublicGetPreparePathsReceiveTheOidcBudget()
    {
        var routes = OidcPrepareProxyConfiguration.CreateRoutes();
        Assert.Collection(routes, route => Assert.Equal("/signin-oidc/internal/prepare", route.Match.Path),
            route => Assert.Equal("/signin-oidc/external/prepare", route.Match.Path));
        Assert.All(routes, route =>
        {
            Assert.Equal(OidcPrepareProxyConfiguration.ClusterId, route.ClusterId);
            Assert.Null(route.Match.Hosts); // Preserve IP, mDNS and forwarded public authority handling.
            Assert.Equal("GET", Assert.Single(route.Match.Methods!));
            Assert.Equal("true", Assert.Single(route.Transforms!)["RequestHeaderOriginalHost"]);
            Assert.InRange(route.Order!.Value, -99, -1);
        });
        var cluster = OidcPrepareProxyConfiguration.CreateCluster();
        Assert.Equal(TimeSpan.FromSeconds(30), cluster.HttpRequest!.ActivityTimeout);
        Assert.Equal("http://127.0.0.1:18080/", Assert.Single(cluster.Destinations!).Value.Address);
        Assert.Equal(TimeSpan.FromSeconds(2), LivenessProxyConfiguration.CreateCluster().HttpRequest!.ActivityTimeout);
    }

    [Theory]
    [InlineData("internal", "192.168.22.19:8080")]
    [InlineData("external", "192.168.100.13:8080")]
    [InlineData("external", "precision-7920-tower.local")]
    public async Task RealColdChallengePastFiveSecondsKeepsItsHostQueryAndCookieWithoutRetry(string network, string host)
    {
        var requests = 0;
        var builder = Builder(); await using var upstream = builder.Build();
        upstream.MapGet("/signin-oidc/{entry}/prepare", async (HttpContext context) =>
        {
            Interlocked.Increment(ref requests);
            Assert.Equal(host, context.Request.Host.Value);
            Assert.Equal("?returnUrl=%2Fai%2Fchat", context.Request.QueryString.Value);
            await Task.Delay(TimeSpan.FromSeconds(6), context.RequestAborted);
            context.Response.Cookies.Append(".AspNetCore.Correlation.fixture", "opaque-test-value", new CookieOptions { Path = "/signin-oidc/" + network, HttpOnly = true, SameSite = SameSiteMode.Lax });
            context.Response.Redirect("/application/o/authorize/?state=opaque-test-state");
        });
        upstream.MapGet("/auth-fallback/{**path}", () => "authentik-port-only");
        await upstream.StartAsync(); var address = Assert.Single(upstream.Urls);
        await using var old = await Proxy.Start(address, host, oldBudget: true);
        await using var current = await Proxy.Start(address, host);
        var path = "/signin-oidc/" + network + "/prepare?returnUrl=%2Fai%2Fchat";
        var responses = await Task.WhenAll(old.Client.GetAsync(path), current.Client.GetAsync(path));
        try
        {
            Assert.Equal(HttpStatusCode.ServiceUnavailable, responses[0].StatusCode);
            Assert.Equal(HttpStatusCode.Found, responses[1].StatusCode);
            Assert.Equal("/application/o/authorize/?state=opaque-test-state", responses[1].Headers.Location!.OriginalString);
            Assert.Contains("path=/signin-oidc/" + network, Assert.Single(responses[1].Headers.GetValues("Set-Cookie")), StringComparison.OrdinalIgnoreCase);
            Assert.Equal(2, requests); // One request to each independent proxy; neither replays the challenge.
        }
        finally { foreach (var response in responses) response.Dispose(); }
        using var other = await current.Client.GetAsync("/signin-oidc/other/prepare"); Assert.Equal(HttpStatusCode.NotFound, other.StatusCode);
        using var callback = await current.Client.GetAsync("/signin-oidc/" + network); Assert.Equal(HttpStatusCode.NotFound, callback.StatusCode);
        using var write = await current.Client.PostAsync(path, null); Assert.Equal(HttpStatusCode.NotFound, write.StatusCode);
        using var wrongPort = new HttpRequestMessage(HttpMethod.Get, path); wrongPort.Headers.Host = "192.168.100.13:8081";
        using var authorityPort = await current.Client.SendAsync(wrongPort);
        Assert.Equal(HttpStatusCode.OK, authorityPort.StatusCode);
        Assert.Equal("authentik-port-only", await authorityPort.Content.ReadAsStringAsync());
        Assert.Equal(2, requests);
    }

    private static WebApplicationBuilder Builder()
    {
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { EnvironmentName = "Test" });
        builder.Logging.ClearProviders(); builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0)); return builder;
    }

    private sealed class Proxy(WebApplication app, HttpClient client) : IAsyncDisposable
    {
        public HttpClient Client => client;
        public static async Task<Proxy> Start(string address, string host, bool oldBudget = false)
        {
            var builder = Builder(); builder.Services.AddSingleton(_ => new MaintenanceStatusReader(new HttpClient(new NoNetwork()), TimeProvider.System));
            var cluster = OidcPrepareProxyConfiguration.CreateCluster() with { Destinations = new Dictionary<string, DestinationConfig> { ["fixture"] = new() { Address = address } } };
            if (oldBudget) cluster = cluster with { HttpRequest = new() { ActivityTimeout = TimeSpan.FromSeconds(5) } };
            var authority = new RouteConfig
            {
                RouteId = "authentik",
                ClusterId = "authentik",
                Order = -100,
                Match = new() { Hosts = ["*:8081"], Path = "{**path}" },
                Transforms = [new Dictionary<string, string> { ["PathPrefix"] = "/auth-fallback" }]
            };
            builder.Services.AddReverseProxy().LoadFromMemory([authority, .. OidcPrepareProxyConfiguration.CreateRoutes()],
                [cluster, new ClusterConfig { ClusterId = "authentik", Destinations = cluster.Destinations }]);
            var app = builder.Build();
            app.UseStatusCodePages(async context =>
            {
                if (context.HttpContext.Response.StatusCode is 502 or 503 or 504)
                    await MaintenanceUnavailableResponse.WritePageAsync(context.HttpContext, Path.Combine(Path.GetTempPath(), "wd-oidc-no-status-" + Guid.NewGuid().ToString("N")));
            });
            app.MapReverseProxy(); await app.StartAsync();
            var client = new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false, UseCookies = false }) { BaseAddress = new Uri(Assert.Single(app.Urls)), Timeout = TimeSpan.FromSeconds(12) };
            client.DefaultRequestHeaders.Host = host; return new(app, client);
        }
        public async ValueTask DisposeAsync() { client.Dispose(); await app.DisposeAsync(); }
    }
    private sealed class NoNetwork : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
    }
}
