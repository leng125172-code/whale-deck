using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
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
            "/rate" => new(HttpStatusCode.TooManyRequests),
            "/partial" => new(HttpStatusCode.PartialContent),
            "/page" => new(HttpStatusCode.OK) { Content = new StringContent("page", null, "text/html") },
            "/oversize" => new(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[12 * 1024 * 1024 + 1]) },
            _ => new(HttpStatusCode.OK) { Content = new ByteArrayContent([123, 125]) }
        });
        using var source = new TavernCardLinkSource(handler);
        var token = CancellationToken.None;
        const string cdn = "https://files.catbox.moe";
        Assert.Equal(new byte[] { 123, 125 }, (await source.DownloadAsync(cdn + "/card", token)).Card);
        Assert.Equal(["files.catbox.moe", "raw.githubusercontent.com"], handler.Destinations);
        await Assert.ThrowsAsync<ArgumentException>(() => source.DownloadAsync(cdn + "/unlisted", token));
        await Assert.ThrowsAsync<ArgumentException>(() => source.DownloadAsync("https://example.org/card.json", token));
        Assert.Equal(["files.catbox.moe", "raw.githubusercontent.com", "files.catbox.moe"], handler.Destinations);
        await Assert.ThrowsAsync<InvalidOperationException>(() => source.DownloadAsync(cdn + "/missing", token));
        var rate = await Assert.ThrowsAsync<InvalidOperationException>(() => source.DownloadAsync(cdn + "/rate", token));
        Assert.Equal("TAVERN_CARD_LINK_RATE_LIMITED", rate.Message);
        await Assert.ThrowsAsync<InvalidOperationException>(() => source.DownloadAsync(cdn + "/partial", token));
        await Assert.ThrowsAsync<ArgumentException>(() => source.DownloadAsync(cdn + "/page", token));
        await Assert.ThrowsAsync<ArgumentException>(() => source.DownloadAsync(cdn + "/oversize", token));
    }

    [Fact]
    public async Task NormalizesOnlyTheKnownRisuEndChunk()
    {
        byte[] fixture = [137, 80, 78, 71, 13, 10, 26, 10, 0, 0, 0, 0, 73, 69, 78, 68, 0, 0, 0, 0];
        var handler = new Transport(_ => new(HttpStatusCode.OK) { Content = new ByteArrayContent(fixture) });
        using var source = new TavernCardLinkSource(handler);
        var risu = await source.DownloadAsync("https://realm.risuai.net/character/3ca54c71-6efe-46a2-b9d0-4f62df23d712", CancellationToken.None);
        Assert.Equal(new byte[] { 0xAE, 0x42, 0x60, 0x82 }, risu.Card[^4..]);
        var direct = await source.DownloadAsync("https://raw.githubusercontent.com/sample/card.png", CancellationToken.None);
        Assert.Equal(fixture, direct.Card);
    }

    [Fact]
    public async Task PerchanceGzipMapsPortableFieldsWithoutTurningHiddenMessagesIntoAGreeting()
    {
        using var compressed = new MemoryStream();
        using (var gzip = new GZipStream(compressed, CompressionMode.Compress, leaveOpen: true))
            gzip.Write("""
                {"addCharacter":{"name":"Role","roleInstruction":"Bio","reminderMessage":"Reminder",
                "initialMessages":[{"author":"ai","content":"Hidden","hiddenFrom":["user"]},{"author":"ai","content":"Hello"}],
                "avatar":{"url":"https://example.org/avatar.png"},"customCode":"sample"}}
                """u8);
        var handler = new Transport(request =>
        {
            Assert.Equal("https://user.uploads.dev/file/6903e991c90fd1dba52c036d917e99c6.gz", request.RequestUri!.AbsoluteUri);
            return new(HttpStatusCode.OK) { Content = new ByteArrayContent(compressed.ToArray()) };
        });
        using var source = new TavernCardLinkSource(handler);
        var card = await source.DownloadAsync(
            "https://perchance.org/ai-character-chat?data=Personality_Advisor~6903e991c90fd1dba52c036d917e99c6.gz",
            CancellationToken.None);
        using var json = JsonDocument.Parse(card.Card);
        var data = json.RootElement.GetProperty("data");
        Assert.Equal("Hello", data.GetProperty("first_mes").GetString());
        Assert.Equal("Bio", data.GetProperty("description").GetString());
        Assert.Equal("https://example.org/avatar.png", data.GetProperty("avatar").GetString());
        Assert.False(data.TryGetProperty("customCode", out _));
    }

    [Theory]
    [InlineData("https://chub.ai/characters/Alice/role?share=1",
        "https://avatars.charhub.io/avatars/Alice/role/chara_card_v2.png")]
    [InlineData("https://www.characterhub.org/Alice/role/",
        "https://avatars.charhub.io/avatars/Alice/role/chara_card_v2.png")]
    [InlineData("https://realm.risuai.net/character/3ca54c71-6efe-46a2-b9d0-4f62df23d712",
        "https://realm.risuai.net/api/v1/download/png-v3/3ca54c71-6efe-46a2-b9d0-4f62df23d712?non_commercial=true")]
    [InlineData("https://aicharactercards.com/cards/147",
        "https://api.aicharactercards.com/api/cards/147/download?format=st")]
    public async Task UsesTheProviderCardDownloadForPublicPages(string page, string download)
    {
        var handler = new Transport(request =>
        {
            Assert.Equal(download, request.RequestUri!.AbsoluteUri);
            return new(HttpStatusCode.OK) { Content = new ByteArrayContent([1, 2]) };
        });
        using var source = new TavernCardLinkSource(handler);
        Assert.Equal(new byte[] { 1, 2 }, (await source.DownloadAsync(page, CancellationToken.None)).Card);
        Assert.Single(handler.Destinations);
    }

    [Fact]
    public async Task PygmalionUnwrapsTheCardAndLoadsItsApprovedPortrait()
    {
        const string id = "a7ca95a1-0c88-4e23-91b3-149db1e78ab9";
        const string avatar = "https://assets.pygmalion.chat/20bcdfbc-a0fd-498c-97cd-505bca0478d3";
        byte[] image = [137, 80, 78, 71, 13, 10, 26, 10];
        var handler = new Transport(request =>
        {
            if (request.RequestUri!.Host == "server.pygmalion.chat")
            {
                Assert.Equal("/api/export/character/" + id + "/v2", request.RequestUri.AbsolutePath);
                return new(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new { character = new { data = new { name = "role", avatar } } })
                };
            }
            Assert.Equal(avatar, request.RequestUri.AbsoluteUri);
            return new(HttpStatusCode.OK) { Content = new ByteArrayContent(image) };
        });
        using var source = new TavernCardLinkSource(handler);
        var result = await source.DownloadAsync("https://pygmalion.chat/character/" + id, CancellationToken.None);
        using var card = JsonDocument.Parse(result.Card);
        Assert.Equal("role", card.RootElement.GetProperty("data").GetProperty("name").GetString());
        Assert.Equal(image, result.Portrait);
        Assert.Equal(["server.pygmalion.chat", "assets.pygmalion.chat"], handler.Destinations);
    }

    [Fact]
    public async Task CommunityRedirectsAndPortraitsStayWithinTheirOwnSource()
    {
        const string id = "a7ca95a1-0c88-4e23-91b3-149db1e78ab9";
        var handler = new Transport(request => request.RequestUri!.Host switch
        {
            "avatars.charhub.io" => Redirect("https://raw.githubusercontent.com/sample/card.json"),
            _ => new(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new { character = new { data = new { avatar = "https://files.catbox.moe/icon.png" } } })
            }
        });
        using var source = new TavernCardLinkSource(handler);
        await Assert.ThrowsAsync<ArgumentException>(() => source.DownloadAsync("https://chub.ai/characters/Alice/role", CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() => source.DownloadAsync("https://pygmalion.chat/character/" + id, CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() => source.DownloadAsync("https://realm.risuai.net/other/" + id, CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() => source.DownloadAsync("https://aicharactercards.com/cards/14a", CancellationToken.None));
        Assert.Equal(["avatars.charhub.io", "server.pygmalion.chat"], handler.Destinations);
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
