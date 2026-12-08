using System.Net;
using WhaleDeck.Infrastructure.Catalog;

namespace WhaleDeck.IntegrationTests;

public sealed class TavernCardLinkSourceTests
{
    [Fact]
    public async Task RevalidatesRedirectsAndOnlyReadsCompleteCardResponses()
    {
        var handler = new Transport(request => request.RequestUri!.AbsolutePath switch
        {
            "/card" => Redirect("https://raw.githubusercontent.com/result"),
            "/unlisted" => Redirect("https://example.org/card.json"),
            "/missing" => new(HttpStatusCode.NotFound),
            "/partial" => new(HttpStatusCode.PartialContent),
            "/page" => new(HttpStatusCode.OK) { Content = new StringContent("page", null, "text/html") },
            "/oversize" => new(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[12 * 1024 * 1024 + 1]) },
            _ => new(HttpStatusCode.OK) { Content = new ByteArrayContent([123, 125]) }
        });
        using var source = new TavernCardLinkSource(handler);
        var token = CancellationToken.None;
        const string cdn = "https://files.catbox.moe";
        Assert.Equal(new byte[] { 123, 125 }, await source.DownloadAsync(cdn + "/card", token));
        Assert.Equal(["files.catbox.moe", "raw.githubusercontent.com"], handler.Destinations);
        await Assert.ThrowsAsync<ArgumentException>(() => source.DownloadAsync(cdn + "/unlisted", token));
        await Assert.ThrowsAsync<ArgumentException>(() => source.DownloadAsync("https://example.org/card.json", token));
        Assert.Equal(["files.catbox.moe", "raw.githubusercontent.com", "files.catbox.moe"], handler.Destinations);
        await Assert.ThrowsAsync<InvalidOperationException>(() => source.DownloadAsync(cdn + "/missing", token));
        await Assert.ThrowsAsync<InvalidOperationException>(() => source.DownloadAsync(cdn + "/partial", token));
        await Assert.ThrowsAsync<ArgumentException>(() => source.DownloadAsync(cdn + "/page", token));
        await Assert.ThrowsAsync<ArgumentException>(() => source.DownloadAsync(cdn + "/oversize", token));
    }

    [Theory]
    [InlineData("8.8.8.8", true)]
    [InlineData("2606:4700::1111", true)]
    [InlineData("10.0.0.1", false)]
    [InlineData("127.0.0.1", false)]
    [InlineData("169.254.169.254", false)]
    [InlineData("::1", false)]
    [InlineData("::ffff:192.168.1.1", false)]
    [InlineData("fc00::1", false)]
    [InlineData("198.18.0.1", false)]
    [InlineData("2001:db8::1", false)]
    public void EnforcesPublicSocketDestinations(string address, bool allowed) =>
        Assert.Equal(allowed, TavernCardLinkSource.IsPublicAddress(IPAddress.Parse(address)));

    private static HttpResponseMessage Redirect(string url) => new(HttpStatusCode.Found)
    {
        Headers = { Location = new Uri(url) }
    };

    private sealed class Transport(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<string> Destinations { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Destinations.Add(request.RequestUri!.Host);
            Assert.Null(request.Headers.Authorization);
            Assert.False(request.Headers.Contains("Cookie"));
            return Task.FromResult(respond(request));
        }
    }
}
