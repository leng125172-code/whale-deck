using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using WhaleDeck.MaintenanceHost;
using Yarp.ReverseProxy.Configuration;

namespace WhaleDeck.UnitTests.Maintenance;

public sealed class JobReadProxyConfigurationTests
{
    [Fact]
    public async Task SlowJobReadsReachGatewayWithoutExtendingWritesOrUnrelatedRoutes()
    {
        var routes = JobReadProxyConfiguration.CreateRoutes();
        var cluster = JobReadProxyConfiguration.CreateCluster();
        Assert.Equal(TimeSpan.FromSeconds(35), cluster.HttpRequest!.ActivityTimeout);
        Assert.Equal("http://127.0.0.1:18080/", Assert.Single(cluster.Destinations!).Value.Address);
        Assert.All(routes, route =>
        {
            Assert.Equal(cluster.ClusterId, route.ClusterId);
            Assert.Equal("GET", Assert.Single(route.Match.Methods!));
            Assert.Equal(-50, route.Order);
        });

        await using var upstream = Builder().Build();
        upstream.MapGet("/{**path}", async (Microsoft.AspNetCore.Http.HttpContext context) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(6), context.RequestAborted);
            return context.Request.Host.Value;
        });
        await upstream.StartAsync();
        var builder = Builder();
        builder.Services.AddReverseProxy().LoadFromMemory(routes, [cluster with
        {
            Destinations = new Dictionary<string, DestinationConfig>
            {
                ["fixture"] = new() { Address = Assert.Single(upstream.Urls) }
            }
        }]);
        await using var proxy = builder.Build();
        proxy.MapReverseProxy();
        await proxy.StartAsync();
        using var client = new HttpClient(new SocketsHttpHandler { UseProxy = false })
        {
            BaseAddress = new Uri(Assert.Single(proxy.Urls)),
            Timeout = TimeSpan.FromSeconds(20)
        };
        const string list = "/api/v1/jobs";
        var job = $"{list}/{Guid.NewGuid()}";
        await Task.WhenAll(new[] { list + "?take=1", job, job + "/events" }.Select(async path =>
            Assert.Equal(client.BaseAddress.Authority, await client.GetStringAsync(path))));
        foreach (var path in new[] { list + "/invalid", job + "/retry-context", job + "/events/extra", job + "/cancel" })
        {
            using var response = await client.GetAsync(path);
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }
        using var cancel = await client.PostAsync(job + "/cancel", null);
        Assert.Equal(HttpStatusCode.NotFound, cancel.StatusCode);
        using var post = await client.PostAsync(job, null);
        Assert.Equal(HttpStatusCode.MethodNotAllowed, post.StatusCode);
    }

    private static WebApplicationBuilder Builder()
    {
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { EnvironmentName = "Test" });
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0));
        return builder;
    }
}
