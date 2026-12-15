using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using WhaleDeck.Application.Sites;
using WhaleDeck.Infrastructure.Sites;

namespace WhaleDeck.IntegrationTests;

public sealed class WebsiteCrlSourceTests
{
    private static readonly IPAddress PublicIp = IPAddress.Parse("93.184.216.34");
    private static readonly Uri Target = new("http://issuer.example/root.crl");

    [Theory]
    [InlineData("127.0.0.1")][InlineData("::ffff:10.1.1.1")][InlineData("169.254.169.254")]
    [InlineData("192.168.0.1")][InlineData("172.31.0.1")][InlineData("100.64.0.1")]
    [InlineData("::1")][InlineData("fe80::1")][InlineData("fc00::1")][InlineData("2001:db8::1")]
    [InlineData("64:ff9b::1")][InlineData("2002::1")][InlineData("3fff::1")]
    public async Task MixedAnswersAreRefusedBeforeConnecting(string ip)
    {
        var calls = 0;
        using var source = new WebsiteCertificateCrlSource((_, _) => Task.FromResult(new[] { PublicIp, IPAddress.Parse(ip) }),
            (_, _, _) => { calls++; throw new InvalidOperationException(); });
        await Assert.ThrowsAsync<WebsiteCertificateCrlSourceException>(() => source.FetchAsync(Target, default));
        Assert.Equal(0, calls);
    }

    [Theory]
    [InlineData("ftp://issuer.example/list")][InlineData("http://issuer.example:8000/list")]
    [InlineData("https://user@issuer.example/list")][InlineData("https://issuer.example/list#x")]
    [InlineData("http://localhost/list")][InlineData("/list")]
    public async Task InvalidEndpointsNeverResolve(string url)
    {
        using var source = new WebsiteCertificateCrlSource((_, _) => throw new InvalidOperationException(),
            (_, _, _) => throw new InvalidOperationException());
        var error = await Assert.ThrowsAsync<WebsiteCertificateCrlSourceException>(() => source.FetchAsync(new Uri(url, UriKind.RelativeOrAbsolute), default));
        Assert.Equal("CRL_SOURCE_ADDRESS_REFUSED", error.Message);
    }

    [Theory]
    [InlineData("ok", null)]
    [InlineData("redirect", "CRL_SOURCE_RESPONSE_REJECTED")]
    [InlineData("compressed", "CRL_SOURCE_RESPONSE_REJECTED")]
    [InlineData("empty", "CRL_SOURCE_RESPONSE_REJECTED")]
    [InlineData("large", "CRL_SOURCE_TOO_LARGE")]
    [InlineData("chunked", "CRL_SOURCE_TOO_LARGE")]
    [InlineData("slow", "CRL_SOURCE_TIMEOUT")]
    public async Task ReadFromOwnedHttpServer(string variant, string? expected)
    {
        var builder = WebApplication.CreateBuilder();
        builder.Configuration["AllowedHosts"] = Target.Host;
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0));
        await using var app = builder.Build();
        var requests = new List<string>();
        app.Run(async context =>
        {
            requests.Add(context.Request.Method + " " + context.Request.Host + context.Request.Path);
            if (context.Request.Headers.Keys.Any(key => !key.Equals("Host", StringComparison.OrdinalIgnoreCase)))
            {
                context.Response.StatusCode = 400;
                return;
            }
            var response = context.Response;
            switch (variant)
            {
                case "redirect": response.Redirect("http://issuer.example/second"); return;
                case "empty": return;
                case "compressed": response.Headers.ContentEncoding = "gzip"; break;
                case "large": response.ContentLength = WebsiteCertificateCrlCheck.MaximumBytes + 1; break;
                case "slow": await Task.Delay(Timeout.Infinite, context.RequestAborted); return;
            }
            var data = new byte[WebsiteCertificateCrlCheck.MaximumBytes];
            data[^1] = 42;
            await response.Body.WriteAsync(data, context.RequestAborted);
            if (variant is "large" or "chunked") await response.Body.WriteAsync(new byte[1], context.RequestAborted);
        });
        await app.StartAsync();
        var endpoint = new IPEndPoint(IPAddress.Loopback, new Uri(app.Urls.Single()).Port);
        var lookups = 0;
        using var source = new WebsiteCertificateCrlSource((host, _) =>
        {
            Assert.Equal("issuer.example", host);
            lookups++;
            return Task.FromResult(new[] { PublicIp });
        }, async (ip, port, token) =>
        {
            Assert.Equal(PublicIp, ip);
            Assert.Equal(80, port);
            var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            try { await socket.ConnectAsync(endpoint, token); return new NetworkStream(socket, true); }
            catch { socket.Dispose(); throw; }
        });
        using var activity = new Activity("test").Start();
        if (expected is null)
        {
            var data = await source.FetchAsync(Target, default);
            Assert.Equal(WebsiteCertificateCrlCheck.MaximumBytes, data.Length);
            Assert.Equal(42, data[^1]);
        }
        else
        {
            var error = await Assert.ThrowsAsync<WebsiteCertificateCrlSourceException>(() => source.FetchAsync(Target, default));
            Assert.Equal(expected, error.Message);
        }
        Assert.Equal(1, lookups);
        Assert.Equal("GET issuer.example/root.crl", Assert.Single(requests));
    }
}
