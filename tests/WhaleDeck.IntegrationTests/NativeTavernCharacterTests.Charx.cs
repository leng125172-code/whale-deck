using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using WhaleDeck.Application.Services;

namespace WhaleDeck.IntegrationTests;

public sealed partial class NativeTavernCharacterTests
{
    private const string CoverPath = "assets/icon/portrait.png";
    private const string NotesPath = "editor.json";
    private static readonly byte[] EditorNotes = """{"editor":"example"}"""u8.ToArray();
    private const string PackCard = """
        {"spec":"chara_card_v3","spec_version":"3.0","data":{
          "name":"附件角色","description":"","personality":"","scenario":"","first_mes":"","mes_example":"",
          "assets":[{"type":"icon","name":"main","ext":"png","uri":"embeded://assets/icon/portrait.png"}]
        }}
        """;

    private static async Task VerifyCharxRoundTrip(HttpClient owner, HttpClient other, HttpClient transferPeer,
        CardLinkFixture links)
    {
        var path = "/api/v1/tavern/characters/" + Guid.NewGuid().ToString("D");
        var cover = InterlacedCardFixture();
        var original = CreateCharx(PackCard, (CoverPath, cover), (NotesPath, EditorNotes));
        using (var response = await PutCharx(owner, path, 0, original))
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using (var response = await other.GetAsync(path + "/card.charx"))
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        using (var response = await transferPeer.GetAsync(path + "/card.charx"))
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);

        using (var response = await owner.PutAsJsonAsync(path,
            new SaveTavernCharacter(1, new("附件角色改名", "", "", "", "", [], ""))))
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using (var bad = await PutCharx(owner, path, 2, CreateCharx(PackCard, (NotesPath, EditorNotes))))
            Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        var damaged = original.ToArray();
        var directoryEntry = damaged.AsSpan().LastIndexOf("PK\x01\x02"u8);
        Assert.True(directoryEntry >= 0);
        damaged[directoryEntry + 16] ^= 1; // Deliberately wrong CRC in this test archive.
        using (var bad = await PutCharx(owner, path, 2, damaged))
            Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        Assert.Equal(2L, (await owner.GetFromJsonAsync<TavernCharacter>(path))!.Version);
        using (var plain = await owner.GetAsync(path + "/card"))
            Assert.Equal(HttpStatusCode.UnprocessableEntity, plain.StatusCode);

        var newId = Guid.NewGuid();
        using (var copied = await owner.PostAsJsonAsync(path + "/copies", new CopyTavernCharacter(newId, 2, "附件副本")))
            Assert.Equal(HttpStatusCode.Created, copied.StatusCode);
        using (var deleted = await owner.DeleteAsync(path + "?expectedVersion=2"))
            Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        using (var absent = await owner.GetAsync(path + "/card.charx"))
            Assert.Equal(HttpStatusCode.NotFound, absent.StatusCode);
        var copy = PathFor(newId);
        using var exported = await owner.GetAsync(copy + "/card.charx");
        Assert.Equal(HttpStatusCode.OK, exported.StatusCode);
        Assert.Equal("application/zip", exported.Content.Headers.ContentType?.MediaType);
        Assert.Equal($"tavern-character-{newId:D}.charx", exported.Content.Headers.ContentDisposition!.FileName?.Trim('"'));
        var files = ReadCharx(await exported.Content.ReadAsByteArrayAsync());
        Assert.Equal(cover, files[CoverPath]);
        Assert.Equal(EditorNotes, files[NotesPath]);
        using (var metadata = JsonDocument.Parse(files["card.json"]))
            Assert.Equal("附件副本", metadata.RootElement.GetProperty("data").GetProperty("name").GetString());
        var png = await owner.GetByteArrayAsync(copy + "/card.png");
        Assert.Equal(1, PngChunks(png).First().Payload[12]); // Adam7 cover was selected and retained.
        var fromPng = PathFor(Guid.NewGuid());
        using (var upload = PngContent(png))
        using (var response = await owner.PutAsync(fromPng + "/card.png?expectedVersion=0", upload))
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var repacked = ReadCharx(await owner.GetByteArrayAsync(fromPng + "/card.charx"));
        Assert.Equal(cover, repacked[CoverPath]);
        Assert.Equal(EditorNotes, repacked[NotesPath]);

        links.Payload = original;
        var fromLink = PathFor(Guid.NewGuid());
        using (var response = await owner.PutAsJsonAsync(fromLink + "/card-link?expectedVersion=0",
            new ImportTavernCharacterLink("https://raw.githubusercontent.com/example/cards/main/role.charx")))
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal(cover, ReadCharx(await owner.GetByteArrayAsync(fromLink + "/card.charx"))[CoverPath]);

        var fromJson = PathFor(Guid.NewGuid());
        var dataUri = "data:image/png;base64," + Convert.ToBase64String(cover);
        var standalone = PackCard.Replace("embeded://" + CoverPath, dataUri, StringComparison.Ordinal);
        using (var upload = new StringContent(standalone, Encoding.UTF8, "application/json"))
        using (var response = await owner.PutAsync(fromJson + "/card?expectedVersion=0", upload))
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using var roundTrip = JsonDocument.Parse(await owner.GetStringAsync(fromJson + "/card"));
        Assert.Equal(dataUri, roundTrip.RootElement.GetProperty("data").GetProperty("assets")[0].GetProperty("uri").GetString());
        var fromJsonPackage = ReadCharx(await owner.GetByteArrayAsync(fromJson + "/card.charx"));
        Assert.Equal(cover, Assert.Single(fromJsonPackage, entry => entry.Key != "card.json").Value);

        using (var image = PngContent(AnimatedCardFixture()))
        using (var replaced = await owner.PutAsync(copy + "/avatar.png?expectedVersion=1", image))
            Assert.Equal(HttpStatusCode.OK, replaced.StatusCode);
        var edited = ReadCharx(await owner.GetByteArrayAsync(copy + "/card.charx"));
        Assert.Equal(cover, edited[CoverPath]);
        Assert.Equal(EditorNotes, edited[NotesPath]);
        using (var metadata = JsonDocument.Parse(edited["card.json"]))
        {
            var icons = metadata.RootElement.GetProperty("data").GetProperty("assets").EnumerateArray();
            var primary = Assert.Single(icons, item => item.GetProperty("name").GetString() == "main");
            var primaryPath = primary.GetProperty("uri").GetString()!["embeded://".Length..];
            Assert.Equal(await owner.GetByteArrayAsync(copy + "/avatar.png"), edited[primaryPath]);
        }
        using (var removed = await owner.DeleteAsync(copy + "/avatar.png?expectedVersion=2"))
            Assert.Equal(HttpStatusCode.OK, removed.StatusCode);
        var withNoAvatar = ReadCharx(await owner.GetByteArrayAsync(copy + "/card.charx"));
        Assert.Equal(cover, withNoAvatar[CoverPath]);
        Assert.Equal(EditorNotes, withNoAvatar[NotesPath]);
        using var withoutPrimary = JsonDocument.Parse(withNoAvatar["card.json"]);
        Assert.DoesNotContain(withoutPrimary.RootElement.GetProperty("data").GetProperty("assets").EnumerateArray(),
            asset => asset.GetProperty("name").GetString() == "main");
    }

    private static string PathFor(Guid id) => "/api/v1/tavern/characters/" + id.ToString("D");

    private static async Task<HttpResponseMessage> PutCharx(HttpClient http, string path, int version, byte[] archive)
    {
        using var content = new ByteArrayContent(archive);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/zip");
        return await http.PutAsync(path + "/card.charx?expectedVersion=" + version, content);
    }

    private static byte[] CreateCharx(string card, params (string Path, byte[] Bytes)[] files)
    {
        using var output = new MemoryStream();
        using (var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (path, data) in files.Append(("card.json", Encoding.UTF8.GetBytes(card))))
            {
                using var entry = zip.CreateEntry(path, CompressionLevel.Fastest).Open();
                entry.Write(data);
            }
        }
        return output.ToArray();
    }

    private static Dictionary<string, byte[]> ReadCharx(byte[] bytes)
    {
        using var input = new MemoryStream(bytes);
        using var zip = new ZipArchive(input);
        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var entry in zip.Entries)
        {
            using var output = new MemoryStream();
            using var data = entry.Open();
            data.CopyTo(output);
            files.Add(entry.FullName, output.ToArray());
        }
        return files;
    }
}
