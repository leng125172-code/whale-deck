using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using WhaleDeck.MaintenanceHost;
using Yarp.ReverseProxy.Configuration;

namespace WhaleDeck.UnitTests.Maintenance;

public sealed class TavernApiProxyConfigurationTests
{
    private const string Id = "df9ebe67-3444-47e9-b866-d95edf372f19";

    [Fact]
    public void BudgetsStayScopedAndExistingCardRoutesKeepTheirPriority()
    {
        var routes = TavernApiProxyConfiguration.CreateRoutes();
        Assert.Equal(3, routes.Length);
        Assert.All(routes.Take(2), route =>
        {
            Assert.Equal(-20, route.Order);
            Assert.Equal(TavernApiProxyConfiguration.ClusterId, route.ClusterId);
            Assert.Equal("true", Assert.Single(route.Transforms!)["RequestHeaderOriginalHost"]);
        });
        Assert.All(TavernCardProxyConfiguration.CreateRoutes(), route => Assert.True(route.Order < routes[0].Order));
        var archive = routes[2];
        Assert.Equal(-50, archive.Order);
        Assert.Equal(16 * 1024 * 1024, archive.MaxRequestBodySize);
        Assert.Equal(["GET", "PUT"], archive.Match.Methods);
        Assert.Equal(TimeSpan.FromSeconds(35), TavernApiProxyConfiguration.CreateCluster().HttpRequest!.ActivityTimeout);
        Assert.Equal(TimeSpan.FromSeconds(125), TavernApiProxyConfiguration.CreateArchiveCluster().HttpRequest!.ActivityTimeout);
        Assert.Equal(TimeSpan.FromSeconds(2), LivenessProxyConfiguration.CreateCluster().HttpRequest!.ActivityTimeout);
    }

    [Fact]
    public async Task ActualSixSecondBusinessResponsesFailTheOldBudgetAndPassTheScopedBudgetWithoutRetryingWrites()
    {
        var builder = Builder();
        await using var upstream = builder.Build();
        var writes = 0;
        var archives = 0;
        upstream.MapGet("/api/v1/tavern/characters/{id}", async (CancellationToken token) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(6), token);
            return "real-delayed-character";
        });
        upstream.MapGet("/api/v1/ai/conversations", () => "conversation-list");
        upstream.MapPost("/api/v1/tavern/characters/{id}/copies", async (CancellationToken token) =>
        {
            Interlocked.Increment(ref writes);
            await Task.Delay(TimeSpan.FromSeconds(6), token);
            return "one-copy-write";
        });
        upstream.MapPut("/api/v1/ai/conversations/{id}/archive.jsonl", async (HttpContext context) =>
        {
            Interlocked.Increment(ref archives);
            var buffer = new byte[65536];
            long bytes = 0;
            int read;
            while ((read = await context.Request.Body.ReadAsync(buffer, context.RequestAborted)) > 0) bytes += read;
            await Task.Delay(TimeSpan.FromSeconds(6), context.RequestAborted);
            await context.Response.WriteAsJsonAsync(new { bytes }, context.RequestAborted);
        });
        await upstream.StartAsync();
        await using var oldBudget = await Proxy.Create(Assert.Single(upstream.Urls), oldBudget: true);
        await using var scoped = await Proxy.Create(Assert.Single(upstream.Urls));
        var path = "/api/v1/tavern/characters/" + Id;
        var requests = await Task.WhenAll(oldBudget.Client.GetAsync(path), scoped.Client.GetAsync(path));
        try
        {
            Assert.Equal(HttpStatusCode.ServiceUnavailable, requests[0].StatusCode);
            Assert.Equal("text/html", requests[0].Content.Headers.ContentType!.MediaType);
            Assert.Equal(HttpStatusCode.OK, requests[1].StatusCode);
            Assert.Equal("real-delayed-character", await requests[1].Content.ReadAsStringAsync());
        }
        finally { foreach (var response in requests) response.Dispose(); }
        using (var response = await scoped.Client.PostAsync(path + "/copies", null))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("one-copy-write", await response.Content.ReadAsStringAsync());
            Assert.Equal(1, writes);
        }
        using (var content = new ByteArrayContent(new byte[9 * 1024 * 1024]))
        using (var response = await scoped.Client.PutAsync($"/api/v1/ai/conversations/{Id}/archive.jsonl", content))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Contains("9437184", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
            Assert.Equal(1, archives);
        }
        using (var response = await scoped.Client.GetAsync("/api/v1/ai/conversations"))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("conversation-list", await response.Content.ReadAsStringAsync());
        }
        using (var response = await scoped.Client.GetAsync("/api/v1/ai/conversations-other"))
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        using (var response = await scoped.Client.GetAsync("/api/v1/containers"))
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    private static WebApplicationBuilder Builder()
    {
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { EnvironmentName = "Test" });
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0));
        return builder;
    }

    private sealed class Proxy(WebApplication app, HttpClient client) : IAsyncDisposable
    {
        public HttpClient Client => client;

        public static async Task<Proxy> Create(string address, bool oldBudget = false)
        {
            var builder = Builder();
            builder.Services.AddSingleton(_ => new MaintenanceStatusReader(new HttpClient(new NoNetwork()), TimeProvider.System));
            var destinations = new Dictionary<string, DestinationConfig> { ["fixture"] = new() { Address = address } };
            var business = TavernApiProxyConfiguration.CreateCluster() with { Destinations = destinations };
            if (oldBudget) business = business with { HttpRequest = new() { ActivityTimeout = TimeSpan.FromSeconds(5) } };
            builder.Services.AddReverseProxy().LoadFromMemory(TavernApiProxyConfiguration.CreateRoutes(),
                [business, TavernApiProxyConfiguration.CreateArchiveCluster() with { Destinations = destinations }]);
            var app = builder.Build();
            app.UseStatusCodePages(async context =>
            {
                if (context.HttpContext.Response.StatusCode is 502 or 503 or 504)
                    await MaintenanceUnavailableResponse.WritePageAsync(context.HttpContext,
                        Path.Combine(Path.GetTempPath(), "wd-missing-status-" + Guid.NewGuid().ToString("N")));
            });
            app.MapReverseProxy();
            await app.StartAsync();
            return new(app, new HttpClient(new SocketsHttpHandler { UseProxy = false })
            {
                BaseAddress = new Uri(Assert.Single(app.Urls)),
                Timeout = TimeSpan.FromSeconds(25)
            });
        }

        public async ValueTask DisposeAsync()
        {
            client.Dispose();
            await app.DisposeAsync();
        }
    }

    private sealed class NoNetwork : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
    }
}
