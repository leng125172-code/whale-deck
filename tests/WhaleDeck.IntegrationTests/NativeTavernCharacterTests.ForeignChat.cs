using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using WhaleDeck.Application.Services;

namespace WhaleDeck.IntegrationTests;

public sealed partial class NativeTavernCharacterTests
{
    private static async Task VerifyForeignChatImports(HttpClient owner, HttpClient other)
    {
        var role = Guid.NewGuid();
        using (var added = await owner.PutAsJsonAsync($"/api/v1/tavern/characters/{role:D}",
            new SaveTavernCharacter(0, new("导入目标角色", "", "", "", "不得加入开场白", [], ""))))
            Assert.Equal(HttpStatusCode.Created, added.StatusCode);
        foreach (var entry in TavernForeignChatTests.Formats)
        {
            var format = Assert.IsType<string>(entry[0]);
            var json = Assert.IsType<string>(entry[1]);
            var id = Guid.NewGuid();
            var path = $"/api/v1/ai/conversations/{id:D}";
            var import = path + $"/archive.jsonl?characterId={role:D}&sourceFormat={format}";
            using (var response = await owner.PutAsync(import, Body(json)))
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            using (var retry = await owner.PutAsync(import, Body(json)))
                Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
            var saved = (await owner.GetFromJsonAsync<TavernConversationDetail>(path))!;
            Assert.Equal(["你好", "回复"], saved.Messages.Select(message => message.Text));
            Assert.Equal(["user", "character"], saved.Messages.Select(message => message.Speaker));
            using (var denied = await other.GetAsync(path)) Assert.Equal(HttpStatusCode.NotFound, denied.StatusCode);
            using (var exported = await owner.GetAsync(path + "/archive.jsonl?expectedVersion=1"))
            {
                Assert.Equal(HttpStatusCode.OK, exported.StatusCode);
                var header = JsonNode.Parse((await exported.Content.ReadAsStringAsync()).Split('\n')[0])!;
                Assert.Equal(format, header["chat_metadata"]!["whaledeck_source"]!["format"]!.GetValue<string>());
                Assert.Equal("保留", header["chat_metadata"]!["whaledeck_source"]!["metadata"]!["custom"]!["note"]!.GetValue<string>());
            }
            using (var conflict = await owner.PutAsync(import, Body(json + " ")))
                Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
            using (var removed = await owner.DeleteAsync(path + "?expectedVersion=1"))
                Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
            using (var retryDeleted = await owner.PutAsync(import, Body(json)))
                Assert.Equal(HttpStatusCode.Conflict, retryDeleted.StatusCode);
        }
        var rejected = Guid.NewGuid();
        var rejectPath = $"/api/v1/ai/conversations/{rejected:D}";
        using (var response = await owner.PutAsync(rejectPath + $"/archive.jsonl?characterId={role:D}&sourceFormat=agnai",
            Body("{\"messages\":[{\"msg\":\"valid first\"},{\"msg\":42}]}")))
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using (var response = await owner.GetAsync(rejectPath)) Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        const string multi = """{"histories":{"histories":[{"msgs":[{"src":{"is_human":true},"text":"甲"}]},{"msgs":[{"src":{"is_human":false},"text":"乙"}]}]}}""";
        var selectedPath = rejectPath + $"/archive.jsonl?characterId={role:D}&sourceFormat=cai";
        using (var response = await owner.PutAsync(selectedPath, Body(multi)))
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using (var response = await owner.PutAsync(selectedPath + "&historyIndex=1", Body(multi)))
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var selected = (await owner.GetFromJsonAsync<TavernConversationDetail>(rejectPath))!;
        Assert.Equal("乙", Assert.Single(selected.Messages).Text);
        using (var response = await owner.PutAsync(selectedPath + "&historyIndex=0", Body(multi)))
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);

        static StringContent Body(string json) => new(json, Encoding.UTF8, "application/json");
    }
}
