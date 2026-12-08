using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using WhaleDeck.Application.Services;
using WhaleDeck.MaintenanceHost;
using Yarp.ReverseProxy.Configuration;

namespace WhaleDeck.UnitTests.Maintenance;

public sealed class TavernCardProxyConfigurationTests
{
    [Fact]
    public async Task CardPathsForwardUploadsWithTheirOwnBudgetsAndPreserveOrigin()
    {
        await using var upstream = Builder().Build();
        upstream.MapPut("/{**path}", async (HttpContext context) =>
        {
            await context.Request.Body.CopyToAsync(Stream.Null, context.RequestAborted);
            return new ReceivedCard(context.Request.ContentLength, context.Request.Host.ToString());
        });
        await upstream.StartAsync();
        var routes = TavernCardProxyConfiguration.CreateRoutes();
        Assert.Equal(TavernCharacterCard.MaximumBytes, routes[0].MaxRequestBodySize);
        Assert.Equal(TavernPngCard.MaximumBytes, routes[1].MaxRequestBodySize);
        var cluster = TavernCardProxyConfiguration.CreateCluster() with
        {
            Destinations = new Dictionary<string, DestinationConfig> { ["owned"] = new() { Address = Assert.Single(upstream.Urls) } }
        };
        var builder = Builder();
        builder.Services.AddReverseProxy().LoadFromMemory(routes, [cluster]);
        await using var proxy = builder.Build();
        proxy.MapReverseProxy();
        await proxy.StartAsync();
        using var client = new HttpClient(new SocketsHttpHandler { UseProxy = false })
        {
            BaseAddress = new Uri(Assert.Single(proxy.Urls)), Timeout = TimeSpan.FromSeconds(20)
        };
        const string path = "/api/v1/tavern/characters/aa0a8865-343e-49bd-b01a-72680131bf39/card";
        var bytes = new byte[TavernCharacterCard.MaximumBytes + 1];
        using var png = new HttpRequestMessage(HttpMethod.Put, path + ".png") { Content = new ByteArrayContent(bytes) };
        png.Headers.Host = "panel.invalid:8080";
        using var response = await client.SendAsync(png);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var received = Assert.IsType<ReceivedCard>(await response.Content.ReadFromJsonAsync<ReceivedCard>());
        Assert.Equal(bytes.LongLength, received.Length);
        Assert.Equal("panel.invalid:8080", received.Host);
        using var jsonBody = new ByteArrayContent(bytes);
        using var tooLarge = await client.PutAsync(path, jsonBody);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, tooLarge.StatusCode);
        using var unexpected = await client.PutAsync(path + ".png/extra", null);
        Assert.Equal(HttpStatusCode.NotFound, unexpected.StatusCode);
    }

    private static WebApplicationBuilder Builder()
    {
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { EnvironmentName = "Test" });
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0));
        return builder;
    }

    public sealed record ReceivedCard(long? Length, string Host);
}
