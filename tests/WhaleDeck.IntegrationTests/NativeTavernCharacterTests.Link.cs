using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using WhaleDeck.Application.Services;

namespace WhaleDeck.IntegrationTests;

public sealed partial class NativeTavernCharacterTests
{
    private static async Task VerifyCardLink(HttpClient owner, HttpClient other, HttpClient transferPeer,
        Directory directory, CardLinkFixture source)
    {
        var path = "/api/v1/tavern/characters/" + Guid.NewGuid().ToString("D");
        string Link(int version) => path + "/card-link?expectedVersion=" + version;
        var command = new ImportTavernCharacterLink("https://raw.githubusercontent.com/example/card/main/role.json");
        foreach (var client in new[] { other, transferPeer })
        {
            var csrf = Assert.IsType<CsrfToken>(await client.GetFromJsonAsync<CsrfToken>("/test/csrf"));
            client.DefaultRequestHeaders.Add(CsrfHeader, csrf.Token);
            client.DefaultRequestHeaders.Add("Origin", client.BaseAddress!.GetLeftPart(UriPartial.Authority));
        }
        using (var forbidden = await other.PutAsJsonAsync(Link(0), command))
            Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        Assert.Equal(0, source.Reads);

        using (var created = await owner.PutAsJsonAsync(Link(0), command))
        {
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            Assert.Equal("链接导入", (await created.Content.ReadFromJsonAsync<TavernCharacter>())!.Draft.Name);
        }
        using (var inaccessible = await transferPeer.PutAsJsonAsync(Link(1), command))
            Assert.Equal(HttpStatusCode.NotFound, inaccessible.StatusCode);
        using (var stale = await owner.PutAsJsonAsync(Link(3), command))
            Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Equal(1, source.Reads);

        source.Payload = "invalid"u8.ToArray();
        using (var invalid = await owner.PutAsJsonAsync(Link(1), command))
            Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        Assert.Equal(1, (await owner.GetFromJsonAsync<TavernCharacter>(path))!.Version);

        source.Payload = CardLinkFixture.ValidCard;
        source.OnRead = () => directory.RevokedSubject = "tavern-http-owner";
        using (var revoked = await owner.PutAsJsonAsync(Link(1), command))
            Assert.Equal(HttpStatusCode.Forbidden, revoked.StatusCode);
        source.OnRead = null;
        directory.RevokedSubject = null;
        Assert.Equal(1, (await owner.GetFromJsonAsync<TavernCharacter>(path))!.Version);

        using (var replaced = await owner.PutAsJsonAsync(Link(1), command))
            Assert.Equal(HttpStatusCode.OK, replaced.StatusCode);
        Assert.Equal(2, (await owner.GetFromJsonAsync<TavernCharacter>(path))!.Version);
        using var exported = JsonDocument.Parse(await owner.GetStringAsync(path + "/card"));
        Assert.Equal("保留", exported.RootElement.GetProperty("data").GetProperty("creator").GetString());

        source.Payload = AnimatedCardFixture();
        using (var replaced = await owner.PutAsJsonAsync(Link(2), command))
            Assert.Equal(HttpStatusCode.OK, replaced.StatusCode);
        var png = PngChunks(await owner.GetByteArrayAsync(path + "/card.png"));
        Assert.Equal(2, png.Count(chunk => chunk.Type == "fcTL"));
        Assert.Equal(3, (await owner.GetFromJsonAsync<TavernCharacter>(path))!.Version);

        source.Payload = CardLinkFixture.ValidCard;
        source.Portrait = InterlacedCardFixture();
        using (var replaced = await owner.PutAsJsonAsync(Link(3), new ImportTavernCharacterLink(
            "https://pygmalion.chat/character/a7ca95a1-0c88-4e23-91b3-149db1e78ab9")))
            Assert.Equal(HttpStatusCode.OK, replaced.StatusCode);
        var portrait = PngChunks(await owner.GetByteArrayAsync(path + "/card.png"));
        Assert.Equal(1, portrait[0].Payload[12]);
        Assert.Equal(4L, (await owner.GetFromJsonAsync<TavernCharacter>(path))!.Version);
        source.Portrait = null;
    }

    private sealed class CardLinkFixture : ITavernCardLinkSource
    {
        public static byte[] ValidCard =>
            """
            {"spec":"chara_card_v2","spec_version":"2.0","data":{"name":"链接导入","creator":"保留",
            "description":"","personality":"","scenario":"","first_mes":"","mes_example":""}}
            """u8.ToArray();

        public byte[] Payload { get; set; } = ValidCard;
        public Action? OnRead { get; set; }
        public int Reads { get; private set; }

        public Task<TavernCardDownload> DownloadAsync(string? url, CancellationToken token)
        {
            Reads++;
            OnRead?.Invoke();
            return Task.FromResult(new TavernCardDownload(Payload, Portrait));
        }

        public byte[]? Portrait { get; set; }
    }
}
