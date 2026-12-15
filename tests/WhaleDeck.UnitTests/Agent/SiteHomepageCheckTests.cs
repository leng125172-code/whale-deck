using System.Net;
using System.Net.Sockets;
using System.Runtime.Versioning;
using System.Text;
using WhaleDeck.Agent.Sites;
using WhaleDeck.Application.Sites;

namespace WhaleDeck.UnitTests.Agent;

[SupportedOSPlatform("linux")]
public sealed class SiteHomepageCheckTests
{
    [Fact]
    public void DefaultHostCannotSelectANamedSiteOnTheSameListener()
    {
        var listener = new SiteListener("127.0.0.1", 18080);
        var config = StaticSiteConfiguration.Create([
            new(Guid.NewGuid(), [listener], [], true),
            new(Guid.NewGuid(), [listener], ["whaledeck-default-0.invalid", "whaledeck-default-1.invalid"])], []);
        Assert.Equal("whaledeck-default-2.invalid", SiteHomepageCheck.DefaultHost(config));
    }

    [Theory]
    [InlineData(302, true)]
    [InlineData(404, true)]
    [InlineData(200, false)]
    public async Task PlainHttpChecksUseTheRootOnlyNeverFollowRedirectsAndCheckGeneration(int status, bool matches)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        using var server = new TcpListener(IPAddress.Loopback, 0);
        server.Start();
        var port = ((IPEndPoint)server.LocalEndpoint).Port;
        var generation = new string('a', 64);
        var responseGeneration = matches ? generation : new string('b', 64);
        var task = SiteHomepageCheck.MeasureAsync(new("127.0.0.1", port), new(20000, "one.example"),
            generation, null!, deadline.Token);
        using var connection = await server.AcceptTcpClientAsync(deadline.Token);
        await using var stream = connection.GetStream();
        using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
        Assert.Equal("HEAD / HTTP/1.1", await reader.ReadLineAsync(deadline.Token));
        var headers = new List<string>();
        while (await reader.ReadLineAsync(deadline.Token) is { Length: > 0 } line) headers.Add(line);
        Assert.Contains("Host: one.example", headers);
        var reply = $"HTTP/1.1 {status} Test\r\nX-WhaleDeck-Site-Generation: {responseGeneration}\r\n" +
            "Connection: close\r\nContent-Length: 0\r\nLocation: /other\r\n\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(reply), deadline.Token);
        var result = await task;
        Assert.Equal(matches ? "Response" : "GenerationMismatch", result.Result);
        Assert.Equal(matches ? status : (int?)null, result.Status);
        Assert.False(server.Pending());
    }
}
