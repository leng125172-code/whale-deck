using System.Buffers.Binary;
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
    private static async Task VerifyAvatar(HttpClient owner, HttpClient editor, HttpClient anonymous,
        HttpClient denied, Directory directory)
    {
        var path = PathFor(Guid.NewGuid());
        var avatar = path + "/avatar.png";
        using (var missing = await anonymous.GetAsync(avatar))
            Assert.Equal(HttpStatusCode.Unauthorized, missing.StatusCode);
        using (var missing = await denied.GetAsync(avatar))
            Assert.Equal(HttpStatusCode.Forbidden, missing.StatusCode);
        var origin = editor.BaseAddress!.GetLeftPart(UriPartial.Authority);
        editor.DefaultRequestHeaders.Add("Origin", origin);
        var csrf = Assert.IsType<CsrfToken>(await editor.GetFromJsonAsync<CsrfToken>("/test/csrf"));
        editor.DefaultRequestHeaders.Add(CsrfHeader, csrf.Token);
        using (var created = await editor.PutAsJsonAsync(path,
            new SaveTavernCharacter(0, new("头像所有者", "保存的描述", null, null, "你好", [], null))))
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        using (var empty = await editor.GetAsync(avatar))
            Assert.Equal(HttpStatusCode.NoContent, empty.StatusCode);

        using (var put = PngContent(AnimatedCardFixture()))
        using (var saved = await editor.PutAsync(avatar + "?expectedVersion=1", put))
        {
            Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
            var character = Assert.IsType<TavernCharacter>(await saved.Content.ReadFromJsonAsync<TavernCharacter>());
            Assert.Equal(2, character.Version);
            Assert.Equal("保存的描述", character.Draft.Description);
        }
        using (var image = await editor.GetAsync(avatar))
        {
            Assert.Equal(HttpStatusCode.OK, image.StatusCode);
            Assert.Equal("image/png", image.Content.Headers.ContentType?.MediaType);
            Assert.True(image.Headers.CacheControl?.NoStore);
            var chunks = PngChunks(await image.Content.ReadAsByteArrayAsync());
            Assert.Equal(["IHDR", "acTL", "fcTL", "IDAT", "fcTL", "fdAT", "IEND"], chunks.Select(chunk => chunk.Type));
        }
        var still = PngChunks(await editor.GetByteArrayAsync(avatar + "?still=true"));
        Assert.Equal(["IHDR", "IDAT", "IEND"], still.Select(chunk => chunk.Type));
        Assert.Equal<byte>([0, 30, 0, 0, 255], Inflate(still[1].Payload));
        using (var outside = await owner.GetAsync(avatar))
            Assert.Equal(HttpStatusCode.NotFound, outside.StatusCode);
        using (var outside = await owner.DeleteAsync(avatar + "?expectedVersion=2"))
            Assert.Equal(HttpStatusCode.NotFound, outside.StatusCode);
        using (var damaged = PngContent(AnimatedCardFixture(shortFrame: true)))
        using (var rejected = await editor.PutAsync(avatar + "?expectedVersion=2", damaged))
        {
            Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
            using var problem = JsonDocument.Parse(await rejected.Content.ReadAsStringAsync());
            Assert.Equal("TAVERN_CHARACTER_PNG_INVALID", problem.RootElement.GetProperty("code").GetString());
        }
        using (var stale = await editor.DeleteAsync(avatar + "?expectedVersion=1"))
            Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        using (var withoutTransfer = await editor.GetAsync(path + "/card.png"))
            Assert.Equal(HttpStatusCode.Forbidden, withoutTransfer.StatusCode);
        var draft = (await editor.GetFromJsonAsync<TavernCharacter>(path))!.Draft;
        using (var renamed = await editor.PutAsJsonAsync(path, new SaveTavernCharacter(2, draft with { Name = "改名后" })))
            Assert.Equal(HttpStatusCode.OK, renamed.StatusCode);
        var copy = Guid.NewGuid();
        using (var copied = await editor.PostAsJsonAsync(path + "/copies", new CopyTavernCharacter(copy, 3, "头像副本")))
            Assert.Equal(HttpStatusCode.Created, copied.StatusCode);
        var originalImage = await editor.GetByteArrayAsync(avatar);
        Assert.Equal(originalImage, await editor.GetByteArrayAsync(PathFor(copy) + "/avatar.png"));
        using (var removed = await editor.DeleteAsync(avatar + "?expectedVersion=3"))
            Assert.Equal(4, (await removed.Content.ReadFromJsonAsync<TavernCharacter>())!.Version);
        using (var empty = await editor.GetAsync(avatar))
            Assert.Equal(HttpStatusCode.NoContent, empty.StatusCode);
        Assert.Equal(originalImage, await editor.GetByteArrayAsync(PathFor(copy) + "/avatar.png"));
        directory.RevokedSubject = "tavern-http-other";
        using (var revoked = await editor.GetAsync(PathFor(copy) + "/avatar.png"))
            Assert.Equal(HttpStatusCode.Forbidden, revoked.StatusCode);
        directory.RevokedSubject = null;
    }

    private static async Task VerifyPngRoundTrip(HttpClient owner, HttpClient withoutTransfer, HttpClient transferPeer)
    {
        var id = Guid.NewGuid();
        var character = "/api/v1/tavern/characters/" + id.ToString("D");
        var picture = character + "/card.png";
        var input = AnimatedCardFixture();
        using (var content = PngContent(input))
        using (var response = await owner.PutAsync(picture + "?expectedVersion=0", content))
        {
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            var value = Assert.IsType<TavernCharacter>(await response.Content.ReadFromJsonAsync<TavernCharacter>());
            Assert.Equal("动画角色", value.Draft.Name);
        }
        using (var response = await withoutTransfer.GetAsync(picture))
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        using (var response = await transferPeer.GetAsync(picture))
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);

        var draft = (await owner.GetFromJsonAsync<TavernCharacter>(character))!.Draft;
        using (var response = await owner.PutAsJsonAsync(character, new SaveTavernCharacter(1, draft with { Name = "更新后的动画角色" })))
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        input[^1] ^= 1;
        using (var content = PngContent(input))
        using (var response = await owner.PutAsync(picture + "?expectedVersion=2", content))
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using (var content = PngContent(AnimatedCardFixture(shortFrame: true)))
        using (var response = await owner.PutAsync(picture + "?expectedVersion=2", content))
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(2L, (await owner.GetFromJsonAsync<TavernCharacter>(character))!.Version);

        var copyId = Guid.NewGuid();
        using (var response = await owner.PostAsJsonAsync(character + "/copies", new CopyTavernCharacter(copyId, 2, "动画副本")))
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using (var response = await owner.DeleteAsync(character + "?expectedVersion=2"))
            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        using (var response = await owner.GetAsync(picture))
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        using var exported = await owner.GetAsync($"/api/v1/tavern/characters/{copyId:D}/card.png");
        Assert.Equal(HttpStatusCode.OK, exported.StatusCode);
        Assert.Equal("image/png", exported.Content.Headers.ContentType?.MediaType);
        Assert.Equal("attachment", exported.Content.Headers.ContentDisposition?.DispositionType);
        var chunks = PngChunks(await exported.Content.ReadAsByteArrayAsync());
        Assert.Equal(["IHDR", "acTL", "fcTL", "IDAT", "fcTL", "fdAT", "tEXt", "IEND"], chunks.Select(chunk => chunk.Type));
        Assert.Equal<byte>([0, 30, 0, 0, 255], Inflate(chunks[3].Payload));
        Assert.Equal<byte>([0, 0, 0, 90, 255], Inflate(chunks[5].Payload[4..]));
        Assert.True(chunks[6].Payload.AsSpan().StartsWith("ccv3\0"u8));
        using var metadata = JsonDocument.Parse(Convert.FromBase64String(Encoding.ASCII.GetString(chunks[6].Payload[5..])));
        Assert.Equal("chara_card_v3", metadata.RootElement.GetProperty("spec").GetString());
        Assert.Equal("动画副本", metadata.RootElement.GetProperty("data").GetProperty("name").GetString());
        Assert.Equal("保留", metadata.RootElement.GetProperty("data").GetProperty("extensions").GetProperty("fixture").GetString());

        var staticCard = $"/api/v1/tavern/characters/{Guid.NewGuid():D}/card.png";
        using (var content = PngContent(InterlacedCardFixture()))
        using (var accepted = await owner.PutAsync(staticCard + "?expectedVersion=0", content))
            Assert.Equal(HttpStatusCode.Created, accepted.StatusCode);
        var interlaced = PngChunks(await owner.GetByteArrayAsync(staticCard));
        Assert.Equal(["IHDR", "IDAT", "tEXt", "IEND"], interlaced.Select(chunk => chunk.Type));
        Assert.Equal<byte>([0, 10, 0, 20, 0, 30, 40], Inflate(interlaced[1].Payload));
        Assert.True(interlaced[2].Payload.AsSpan().StartsWith("chara\0"u8));

        var legacyKeyword = $"/api/v1/tavern/characters/{Guid.NewGuid():D}/card.png";
        using (var content = PngContent(AnimatedCardFixture(legacyKeyword: true)))
        using (var accepted = await owner.PutAsync(legacyKeyword + "?expectedVersion=0", content))
            Assert.Equal(HttpStatusCode.Created, accepted.StatusCode);
        var normalized = PngChunks(await owner.GetByteArrayAsync(legacyKeyword));
        Assert.True(normalized.Single(chunk => chunk.Type == "tEXt").Payload.AsSpan().StartsWith("ccv3\0"u8));
    }

    private static ByteArrayContent PngContent(byte[] bytes)
    {
        var content = new ByteArrayContent(bytes);
        content.Headers.ContentType = new MediaTypeHeaderValue("image/apng");
        return content;
    }

    private static byte[] AnimatedCardFixture(bool shortFrame = false, bool legacyKeyword = false)
    {
        using var stream = new MemoryStream();
        stream.Write([137, 80, 78, 71, 13, 10, 26, 10]);
        PngChunk(stream, "IHDR"u8, [0, 0, 0, 1, 0, 0, 0, 1, 8, 6, 0, 0, 0]);
        PngChunk(stream, "acTL"u8, [0, 0, 0, 2, 0, 0, 0, 0]);
        PngChunk(stream, "fcTL"u8, [0, 0, 0, 0, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 0, 5, 0, 0]);
        PngChunk(stream, "IDAT"u8, Deflate([0, 30, 0, 0, 255]));
        PngChunk(stream, "fcTL"u8, [0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 0, 5, 0, 0]);
        PngChunk(stream, "fdAT"u8, [0, 0, 0, 2, .. Deflate(shortFrame ? [0, 90] : [0, 0, 0, 90, 255])]);
        PngChunk(stream, "tEXt"u8, "comment\0fixture metadata"u8);
        if (!legacyKeyword) PngChunk(stream, "tEXt"u8, "chara\0not the selected payload"u8);
        var json = """
            {"spec":"chara_card_v3","spec_version":"3.0","data":{"name":"动画角色","description":"肖像测试","personality":"",
            "scenario":"","first_mes":"你好","mes_example":"","alternate_greetings":[],"group_only_greetings":[],
            "extensions":{"fixture":"保留"}}}
            """;
        var keyword = legacyKeyword ? "chara\0" : "ccv3\0";
        PngChunk(stream, "tEXt"u8, Encoding.ASCII.GetBytes(keyword + Convert.ToBase64String(Encoding.UTF8.GetBytes(json))));
        PngChunk(stream, "IEND"u8, []);
        return stream.ToArray();
    }

    private static byte[] InterlacedCardFixture()
    {
        using var stream = new MemoryStream();
        stream.Write([137, 80, 78, 71, 13, 10, 26, 10]);
        PngChunk(stream, "IHDR"u8, [0, 0, 0, 2, 0, 0, 0, 2, 8, 0, 0, 0, 1]);
        PngChunk(stream, "IDAT"u8, Deflate([0, 10, 0, 20, 0, 30, 40]));
        const string json = """{"name":"交错角色","description":"","personality":"","scenario":"","first_mes":"","mes_example":""}""";
        PngChunk(stream, "tEXt"u8, Encoding.ASCII.GetBytes("chara\0" + Convert.ToBase64String(Encoding.UTF8.GetBytes(json))));
        PngChunk(stream, "IEND"u8, []);
        return stream.ToArray();
    }

    private static List<(string Type, byte[] Payload)> PngChunks(byte[] bytes)
    {
        ReadOnlySpan<byte> signature = [137, 80, 78, 71, 13, 10, 26, 10];
        Assert.True(bytes.AsSpan().StartsWith(signature));
        var chunks = new List<(string, byte[])>();
        for (var offset = 8; offset < bytes.Length;)
        {
            var size = BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(offset));
            chunks.Add((Encoding.ASCII.GetString(bytes, offset + 4, 4), bytes.AsSpan(offset + 8, size).ToArray()));
            offset += size + 12;
        }
        return chunks;
    }

    private static void PngChunk(Stream stream, ReadOnlySpan<byte> type, ReadOnlySpan<byte> payload)
    {
        Span<byte> number = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(number, payload.Length);
        stream.Write(number);
        stream.Write(type);
        stream.Write(payload);
        uint crc = uint.MaxValue;
        foreach (var value in type.ToArray().Concat(payload.ToArray()))
        {
            crc ^= value;
            for (var bit = 0; bit < 8; bit++) crc = (crc >> 1) ^ ((crc & 1) != 0 ? 0xedb88320u : 0);
        }
        BinaryPrimitives.WriteUInt32BigEndian(number, ~crc);
        stream.Write(number);
    }

    private static byte[] Deflate(byte[] pixels)
    {
        using var output = new MemoryStream();
        using (var zlib = new ZLibStream(output, CompressionLevel.Optimal, leaveOpen: true)) zlib.Write(pixels);
        return output.ToArray();
    }

    private static byte[] Inflate(byte[] data)
    {
        using var input = new MemoryStream(data);
        using var inflater = new ZLibStream(input, CompressionMode.Decompress);
        using var output = new MemoryStream();
        inflater.CopyTo(output);
        return output.ToArray();
    }
}
