using System.Collections.Concurrent;
using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using WhaleDeck.MaintenanceHost;
using Yarp.ReverseProxy.Configuration;
using Yarp.ReverseProxy.Model;

namespace WhaleDeck.UnitTests.Maintenance;

public sealed class WebsiteApiProxyConfigurationTests
{
    private const string Id = "28c6cd2a-272a-4791-a9b0-dbd1d5f871bc";
    private const string Sites = "/api/v1/websites";
    private const string Acme = Sites + "/certificates/acme";

    [Fact]
    public async Task OnlyWebsiteOperationsSelectLongerBudgetsAndOnlyExactOrderPostsGetTheLongest()
    {
        var routes = WebsiteApiProxyConfiguration.CreateRoutes();
        var clusters = WebsiteApiProxyConfiguration.CreateClusters().ToDictionary(c => c.ClusterId);
        Assert.Equal(TimeSpan.FromSeconds(35), clusters[WebsiteApiProxyConfiguration.ClusterId].HttpRequest!.ActivityTimeout);
        Assert.Equal(TimeSpan.FromSeconds(75), clusters[WebsiteApiProxyConfiguration.AcmeLookup].HttpRequest!.ActivityTimeout);
        Assert.Equal(TimeSpan.FromSeconds(660), clusters[WebsiteApiProxyConfiguration.AcmeOrder].HttpRequest!.ActivityTimeout);
        Assert.All(clusters.Values, c => Assert.Equal("http://127.0.0.1:18080/", Assert.Single(c.Destinations!).Value.Address));
        Assert.All(routes, r =>
        {
            Assert.True(r.Order is > -100 and < 0);
            Assert.Equal("true", Assert.Single(r.Transforms!)["RequestHeaderOriginalHost"]);
            if (r.ClusterId != WebsiteApiProxyConfiguration.ClusterId)
            {
                Assert.Equal(8192, r.MaxRequestBodySize);
                Assert.Equal(["POST"], r.Match.Methods);
            }
        });
        var builder = Builder();
        builder.Services.AddReverseProxy().LoadFromMemory(routes, clusters.Values.ToArray());
        await using var app = builder.Build();
        app.UseRouting();
        app.Use(async (HttpContext context, RequestDelegate _) =>
        {
            var route = context.GetEndpoint()?.Metadata.GetMetadata<RouteModel>();
            await context.Response.WriteAsync(route?.Config.ClusterId ?? "default");
        });
        app.MapReverseProxy();
        await app.StartAsync();
        using var client = Client(app);
        async Task Match(HttpMethod method, string path, string expected)
        {
            using var request = new HttpRequestMessage(method, path);
            using var response = await client.SendAsync(request);
            Assert.Equal(expected, await response.Content.ReadAsStringAsync());
        }
        foreach (var suffix in new[] { "", "/runtime", "/" + Id + "/draft/receipt", "/certificates/" + Id + "/inspection" })
            await Match(HttpMethod.Get, Sites + suffix, WebsiteApiProxyConfiguration.ClusterId);
        await Match(HttpMethod.Put, Sites + "/" + Id + "/draft", WebsiteApiProxyConfiguration.ClusterId);
        foreach (var action in new[] { "submit", "complete" })
            await Match(HttpMethod.Post, $"{Acme}/{Id}/{action}", WebsiteApiProxyConfiguration.AcmeOrder);
        await Match(HttpMethod.Post, Acme + "/directory", WebsiteApiProxyConfiguration.AcmeLookup);
        await Match(HttpMethod.Post, $"{Acme}/{Id}/review", WebsiteApiProxyConfiguration.AcmeLookup);
        await Match(HttpMethod.Post, $"{Acme}/{Id}/verify", WebsiteApiProxyConfiguration.ClusterId);
        await Match(HttpMethod.Post, $"{Acme}/invalid/submit", WebsiteApiProxyConfiguration.ClusterId);
        await Match(HttpMethod.Post, $"{Acme}/{Id}/complete/extra", WebsiteApiProxyConfiguration.ClusterId);
        await Match(HttpMethod.Get, $"{Acme}/{Id}/submit", WebsiteApiProxyConfiguration.ClusterId);
        await Match(HttpMethod.Delete, Sites + "/runtime", "default");
        foreach (var path in new[] { Sites + "-other", "/api/v1/jobs", "/api/v1/auth/me", "/health/live", "/maintenance/status" })
            await Match(HttpMethod.Get, path, "default");
    }

    [Fact]
    public async Task RuntimeDraftAndCertificateInspectionSurviveSixSecondsOfSilenceWithoutRepeatingWrites()
    {
        var builder = Builder();
        await using var upstream = builder.Build();
        var hits = new ConcurrentDictionary<string, int>();
        upstream.Run(async context =>
        {
            var method = context.Request.Method;
            var path = context.Request.Path.Value!;
            hits.AddOrUpdate(context.Request.Host.Host + method + path, 1, (_, count) => count + 1);
            if (method == "PUT")
            {
                using var reader = new StreamReader(context.Request.Body);
                if (await reader.ReadToEndAsync() != "draft") { context.Response.StatusCode = 400; return; }
            }
            await Task.Delay(TimeSpan.FromSeconds(6), context.RequestAborted);
            await context.Response.WriteAsync(method + path, context.RequestAborted);
        });
        await upstream.StartAsync();
        var destination = new Dictionary<string, DestinationConfig> { ["fixture"] = new() { Address = Assert.Single(upstream.Urls) } };
        async Task Probe(bool original)
        {
            var web = Builder();
            web.Services.AddSingleton(_ => new MaintenanceStatusReader(new HttpClient(new NoNetwork()), TimeProvider.System));
            var gateway = new ClusterConfig { ClusterId = "gateway", Destinations = destination,
                HttpRequest = new() { ActivityTimeout = TimeSpan.FromSeconds(5) } };
            var routes = new List<RouteConfig> { new() { RouteId = "default", ClusterId = gateway.ClusterId,
                Match = new() { Path = "{**remainder}" },
                Transforms = [new Dictionary<string, string> { ["RequestHeaderOriginalHost"] = "true" }] } };
            var clusters = new List<ClusterConfig> { gateway };
            if (!original)
            {
                routes.AddRange(WebsiteApiProxyConfiguration.CreateRoutes());
                clusters.AddRange(WebsiteApiProxyConfiguration.CreateClusters().Select(c => c with { Destinations = destination }));
            }
            web.Services.AddReverseProxy().LoadFromMemory(routes, clusters);
            await using var proxy = web.Build();
            proxy.UseStatusCodePages(async status =>
            {
                if (status.HttpContext.Response.StatusCode is 502 or 503 or 504)
                    await MaintenanceUnavailableResponse.WritePageAsync(status.HttpContext,
                        Path.Combine(Path.GetTempPath(), "wd-no-status-" + Guid.NewGuid().ToString("N")));
            });
            proxy.MapReverseProxy();
            await proxy.StartAsync();
            using var client = Client(proxy);
            var host = original ? "old.example" : "current.example";
            client.DefaultRequestHeaders.Host = host;
            async Task Send(HttpMethod method, string path)
            {
                using var request = new HttpRequestMessage(method, path);
                if (method == HttpMethod.Put) request.Content = new StringContent("draft");
                using var reply = await client.SendAsync(request);
                if (original || path == "/api/v1/jobs")
                {
                    Assert.Equal(HttpStatusCode.ServiceUnavailable, reply.StatusCode);
                    Assert.Equal("text/html", reply.Content.Headers.ContentType?.MediaType);
                }
                else
                {
                    Assert.Equal(HttpStatusCode.OK, reply.StatusCode);
                    Assert.Equal(method.Method + path, await reply.Content.ReadAsStringAsync());
                }
                Assert.Equal(1, hits[host + method.Method + path]);
            }
            await Task.WhenAll(Send(HttpMethod.Get, Sites + "/runtime"),
                Send(HttpMethod.Put, Sites + "/" + Id + "/draft"),
                Send(HttpMethod.Get, Sites + "/certificates/" + Id + "/inspection"),
                Send(HttpMethod.Get, "/api/v1/jobs"));
        }
        await Task.WhenAll(Probe(true), Probe(false));
        Assert.Equal(8, hits.Values.Sum());
    }

    private static WebApplicationBuilder Builder()
    {
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { EnvironmentName = "Test" });
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0));
        return builder;
    }

    private static HttpClient Client(WebApplication app) => new(new SocketsHttpHandler { UseProxy = false })
    {
        BaseAddress = new Uri(Assert.Single(app.Urls)), Timeout = TimeSpan.FromSeconds(30)
    };

    private sealed class NoNetwork : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
    }
}
