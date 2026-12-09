using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using WhaleDeck.Application.Services;

namespace WhaleDeck.IntegrationTests;

public sealed partial class NativeTavernCharacterTests
{
    private static async Task VerifyChatArchives(HttpClient owner, HttpClient secondSession, HttpClient other,
        HttpClient anonymous, HttpClient denied)
    {
        var role = Guid.NewGuid();
        var id = Guid.NewGuid();
        var path = $"/api/v1/ai/conversations/{id:D}";
        var archivePath = $"{path}/archive.jsonl?characterId={role:D}";
        const string input = """
            {"user_name":"旅人","character_name":"原卡名称","create_date":"2026-01-02T03:04:05Z","chat_metadata":{"note_prompt":"笔记","whaledeck":{"title":"来自文件","custom":"保留"}},"unknown":{"foo":42}}
            {"name":"旅人","is_user":true,"send_date":"2026-01-02T03:05:05Z","mes":"你好\n世界","extra":{"isSmallSys":true,"custom":"秘密附加"}}
            {"name":"角色","is_user":false,"send_date":"legacy time","mes":"","swipes":["","候选"],"extra":{"custom":[1,2]}}
            """;
        using (var added = await owner.PutAsJsonAsync($"/api/v1/tavern/characters/{role:D}",
            new SaveTavernCharacter(0, new("新的角色名", "", "", "", "这个开场白不应插入", [], ""))))
            Assert.Equal(HttpStatusCode.Created, added.StatusCode);
        using (var response = await anonymous.GetAsync(path + "/archive.jsonl?expectedVersion=1"))
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        using (var response = await denied.GetAsync(path + "/archive.jsonl?expectedVersion=1"))
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        var imported = await Import(archivePath, input);
        Assert.Equal("来自文件", imported.Title);
        Assert.Equal(1, imported.Version);
        Assert.Equal(imported, await Import(archivePath, input));
        var view = (await owner.GetFromJsonAsync<TavernConversationDetail>(path))!;
        Assert.Equal(2, view.Messages.Length);
        Assert.True(view.Messages[0].Excluded);
        Assert.Equal("你好\n世界", view.Messages[0].Text);
        Assert.Equal("", view.Messages[1].Text);
        Assert.Null(view.Conversation.Origin);
        using (var foreignExport = await other.GetAsync(path + "/archive.jsonl?expectedVersion=1"))
            Assert.Equal(HttpStatusCode.NotFound, foreignExport.StatusCode);
        var otherCsrf = (await other.GetFromJsonAsync<CsrfToken>("/test/csrf"))!;
        using (var foreignImport = new HttpRequestMessage(HttpMethod.Put,
            $"/api/v1/ai/conversations/{Guid.NewGuid():D}/archive.jsonl?characterId={role:D}") { Content = Body(input) })
        {
            foreignImport.Headers.Add("Origin", other.BaseAddress!.GetLeftPart(UriPartial.Authority));
            foreignImport.Headers.Add(CsrfHeader, otherCsrf.Token);
            using var response = await other.SendAsync(foreignImport);
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }
        using (var exported = await owner.GetAsync(path + "/archive.jsonl?expectedVersion=1"))
        {
            Assert.Equal(HttpStatusCode.OK, exported.StatusCode);
            Assert.Equal("application/x-ndjson", exported.Content.Headers.ContentType!.MediaType);
            Assert.Contains("no-store", exported.Headers.CacheControl!.ToString(), StringComparison.Ordinal);
            var lines = (await exported.Content.ReadAsStringAsync()).Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .Select(line => JsonNode.Parse(line)!).ToArray();
            Assert.Equal(3, lines.Length);
            Assert.Equal("笔记", lines[0]["chat_metadata"]!["note_prompt"]!.GetValue<string>());
            Assert.Equal("保留", lines[0]["chat_metadata"]!["whaledeck"]!["custom"]!.GetValue<string>());
            Assert.Equal(42, lines[0]["unknown"]!["foo"]!.GetValue<int>());
            Assert.Equal("秘密附加", lines[1]["extra"]!["custom"]!.GetValue<string>());
            Assert.Equal("候选", lines[2]["swipes"]![1]!.GetValue<string>());
            var newId = Guid.NewGuid();
            var roundTrip = await Import($"/api/v1/ai/conversations/{newId:D}/archive.jsonl?characterId={role:D}",
                await exported.Content.ReadAsStringAsync());
            Assert.Equal("来自文件", roundTrip.Title);
        }
        using (var response = await secondSession.PutAsJsonAsync($"{path}/messages/{view.Messages[0].Id:D}",
            new EditTavernMessage(1, "修改后的正文", false)))
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using (var exported = await secondSession.GetAsync(path + "/archive.jsonl?expectedVersion=2"))
        {
            var lines = (await exported.Content.ReadAsStringAsync()).Split('\n', StringSplitOptions.RemoveEmptyEntries);
            var changed = JsonNode.Parse(lines[1])!;
            Assert.Equal("修改后的正文", changed["mes"]!.GetValue<string>());
            Assert.False(changed["extra"]!["isSmallSys"]!.GetValue<bool>());
            Assert.Equal("秘密附加", changed["extra"]!["custom"]!.GetValue<string>());
        }
        var rejected = Guid.NewGuid();
        var rejectPath = $"/api/v1/ai/conversations/{rejected:D}/archive.jsonl?characterId={role:D}";
        using (var invalid = await owner.PutAsync(rejectPath, Body(input + "\n{" )))
            Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        using (var missing = await owner.GetAsync($"/api/v1/ai/conversations/{rejected:D}"))
            Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        using (var occupied = await owner.PutAsync(archivePath, Body(input + "\n{}")))
            Assert.Equal(HttpStatusCode.BadRequest, occupied.StatusCode);
        var largeId = Guid.NewGuid();
        var largePath = $"/api/v1/ai/conversations/{largeId:D}";
        var large = new StringBuilder("{\"chat_metadata\":{}}\n");
        var line = "{\"is_user\":true,\"mes\":\"" + new string('x', 16000) + "\",\"extra\":{}}\n";
        for (var index = 0; index < 600; index++) large.Append(line);
        var largeContent = large.ToString();
        Assert.True(Encoding.UTF8.GetByteCount(largeContent) > 9 * 1024 * 1024);
        await Import(largePath + $"/archive.jsonl?characterId={role:D}", largeContent);
        var largeView = (await secondSession.GetFromJsonAsync<TavernConversationDetail>(largePath))!;
        Assert.Equal(30, largeView.Messages.Length);
        Assert.Equal(600, largeView.Messages[^1].Position);
        Assert.True(largeView.Before.HasValue);
        using (var exportedLarge = await owner.GetAsync(largePath + "/archive.jsonl?expectedVersion=1"))
        {
            Assert.Equal(HttpStatusCode.OK, exportedLarge.StatusCode);
            Assert.True(exportedLarge.Content.Headers.ContentLength > 9 * 1024 * 1024);
        }
        using (var removeLarge = await owner.DeleteAsync(largePath + "?expectedVersion=1"))
            Assert.Equal(HttpStatusCode.NoContent, removeLarge.StatusCode);
        using (var deleted = await owner.DeleteAsync(path + "?expectedVersion=2"))
            Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        using (var resurrection = await owner.PutAsync(archivePath, Body(input)))
            Assert.Equal(HttpStatusCode.Conflict, resurrection.StatusCode);

        async Task<TavernConversation> Import(string uri, string json)
        {
            using var response = await owner.PutAsync(uri, Body(json));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return (await response.Content.ReadFromJsonAsync<TavernConversation>())!;
        }

        static StringContent Body(string json) => new(json, Encoding.UTF8, "application/x-ndjson");
    }
}
