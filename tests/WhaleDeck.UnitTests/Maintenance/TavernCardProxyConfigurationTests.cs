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
            if (context.Request.Path.Value!.EndsWith("/card-link", StringComparison.Ordinal))
                await Task.Delay(TimeSpan.FromSeconds(6), context.RequestAborted);
            await context.Request.Body.CopyToAsync(Stream.Null, context.RequestAborted);
            return new ReceivedCard(context.Request.ContentLength, context.Request.Host.ToString());
        });
        upstream.MapDelete("/{**path}", () => Results.Ok());
        await upstream.StartAsync();
        var routes = TavernCardProxyConfiguration.CreateRoutes();
        Assert.Equal(TavernCharacterCard.MaximumBytes, routes[0].MaxRequestBodySize);
        Assert.Equal(TavernPngCard.MaximumBytes, routes[1].MaxRequestBodySize);
        Assert.Equal(8192, routes[2].MaxRequestBodySize);
        Assert.Equal(TavernCharxCard.MaximumBytes, routes[3].MaxRequestBodySize);
        Assert.Equal(TavernPngCard.MaximumImageBytes, routes[4].MaxRequestBodySize);
        Assert.Equal(TavernPngCard.MaximumImageBytes, routes[5].MaxRequestBodySize);
        Assert.Equal("tavern-avatar.png", routes[4].RouteId);
        Assert.Equal("tavern-persona-avatar.png", routes[5].RouteId);
        var cluster = TavernCardProxyConfiguration.CreateCluster() with
        {
            Destinations = new Dictionary<string, DestinationConfig> { ["owned"] = new() { Address = Assert.Single(upstream.Urls) } }
        };
        var linkCluster = TavernCardProxyConfiguration.CreateLinkCluster() with { Destinations = cluster.Destinations };
        Assert.Equal(TimeSpan.FromSeconds(55), linkCluster.HttpRequest!.ActivityTimeout);
        var builder = Builder();
        builder.Services.AddReverseProxy().LoadFromMemory(routes, [cluster, linkCluster]);
        await using var proxy = builder.Build();
        proxy.MapReverseProxy();
        await proxy.StartAsync();
        using var client = new HttpClient(new SocketsHttpHandler { UseProxy = false })
        {
            BaseAddress = new Uri(Assert.Single(proxy.Urls)),
            Timeout = TimeSpan.FromSeconds(20)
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
        using var linkBody = JsonContent.Create(new { url = "https://raw.githubusercontent.com/example/card/main/role.json" });
        using var link = await client.PutAsync(path + "-link", linkBody);
        Assert.Equal(HttpStatusCode.OK, link.StatusCode);
        using var oversizedLinkBody = new ByteArrayContent(new byte[8193]);
        using var oversizedLink = await client.PutAsync(path + "-link", oversizedLinkBody);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, oversizedLink.StatusCode);
        using var archive = new ByteArrayContent(new byte[TavernPngCard.MaximumBytes + 1]);
        using var charx = await client.PutAsync(path + ".charx", archive);
        Assert.Equal(HttpStatusCode.OK, charx.StatusCode);
        const string avatar = "/api/v1/tavern/characters/aa0a8865-343e-49bd-b01a-72680131bf39/avatar.png";
        using var avatarBody = new ByteArrayContent(bytes);
        using var uploaded = await client.PutAsync(avatar, avatarBody);
        Assert.Equal(HttpStatusCode.OK, uploaded.StatusCode);
        using var deleted = await client.DeleteAsync(avatar);
        Assert.Equal(HttpStatusCode.OK, deleted.StatusCode);
        using var oversized = new HttpRequestMessage(HttpMethod.Put, avatar)
        {
            Content = new ByteArrayContent(new byte[TavernPngCard.MaximumImageBytes + 1])
        };
        oversized.Headers.ExpectContinue = true;
        using var oversizedAvatar = await client.SendAsync(oversized);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, oversizedAvatar.StatusCode);
        var personaAvatar = avatar.Replace("/characters/", "/personas/", StringComparison.Ordinal);
        using var personaBody = new ByteArrayContent(bytes);
        using var personaRequest = new HttpRequestMessage(HttpMethod.Put, personaAvatar) { Content = personaBody };
        personaRequest.Headers.Host = "panel.invalid:8080";
        using var personaUploaded = await client.SendAsync(personaRequest);
        Assert.Equal(HttpStatusCode.OK, personaUploaded.StatusCode);
        var personaReceived = (await personaUploaded.Content.ReadFromJsonAsync<ReceivedCard>())!;
        Assert.Equal(bytes.LongLength, personaReceived.Length);
        Assert.Equal("panel.invalid:8080", personaReceived.Host);
        using var personaDeleted = await client.DeleteAsync(personaAvatar);
        Assert.Equal(HttpStatusCode.OK, personaDeleted.StatusCode);
        using var oversizedPersona = new HttpRequestMessage(HttpMethod.Put, personaAvatar)
        { Content = new ByteArrayContent(new byte[TavernPngCard.MaximumImageBytes + 1]) };
        oversizedPersona.Headers.ExpectContinue = true;
        using var personaRejected = await client.SendAsync(oversizedPersona);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, personaRejected.StatusCode);
        using var personaExtra = await client.PutAsync(personaAvatar + "/extra", null);
        Assert.Equal(HttpStatusCode.NotFound, personaExtra.StatusCode);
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
