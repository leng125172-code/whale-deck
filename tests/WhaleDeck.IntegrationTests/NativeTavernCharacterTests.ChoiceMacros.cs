using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using WhaleDeck.Application.Services;
using WhaleDeck.Infrastructure.Persistence;

namespace WhaleDeck.IntegrationTests;

public sealed partial class NativeTavernCharacterTests
{
    private static async Task VerifyChoiceMacros(HttpClient owner, HttpClient other, HttpClient anonymous,
        HttpClient denied, PlatformDbContext db)
    {
        const string raw = "{{pick:a,b,c,d}}|{{random:only}}|{{pick:: 甲 :: 乙 :: 丙 }}";
        const string expected = "b|only| 乙 "; // Independent pinned evaluator + numeric seedrandom fixture.
        const string saved = "seed {{random:a,b,c}} {{pick:a,b,c}}";
        var role = Guid.NewGuid(); var chat = Guid.NewGuid(); var book = Guid.NewGuid();
        var path = $"/api/v1/ai/conversations/{chat:D}";
        using (var response = await owner.PutAsJsonAsync($"/api/v1/tavern/characters/{role:D}", new SaveTavernCharacter(0, new("choices", "", "", "", "", [], ""))))
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var prompts = (await owner.GetFromJsonAsync<TavernPromptSettings>("/api/v1/tavern/prompts"))!;
        using (var response = await owner.PutAsJsonAsync("/api/v1/tavern/prompts", new SaveTavernPrompts(prompts.Version, TavernPrompts.Empty.Draft with { Auxiliary = raw })))
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var input = "{\"chat_metadata\":{\"chat_id_hash\":42,\"unknown\":\"kept\"}}\n" + JsonSerializer.Serialize(new { is_user = true, mes = saved }) + "\n";
        await Import(chat, input);
        using (var response = await owner.PutAsJsonAsync($"/api/v1/tavern/worldbooks/{book:D}", new SaveTavernWorldBook(0,
            new("choices", "", [new(0, ["{{pick:seed}}"], [], "choices", "PRIVATE_CHOICE_BODY")])))) Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using (var response = await owner.PutAsJsonAsync($"/api/v1/tavern/worldbooks/bindings/chat/{chat:D}", new SaveTavernWorldBookBinding(0, 1, [book])))
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var rulesPath = "/api/v1/tavern/regex/" + Guid.Empty.ToString("D");
        var rules = (await owner.GetFromJsonAsync<TavernRegexSettings>(rulesPath))!;
        using (var response = await owner.PutAsJsonAsync(rulesPath, new SaveTavernRegexSettings(rules.Version, true,
            [new("choice-regex", "choice", "/{{pick:a+b}}/g", "{{pick:done}}", [], [5], PromptOnly: true, SubstituteRegex: 2)])))
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var beforeHeader = await db.Database.SqlQuery<string>($"SELECT header_json::text AS \"Value\" FROM tavern_conversations WHERE id={chat}").SingleAsync();
        var audit = await db.AuditEvents.CountAsync();
        for (var iteration = 0; iteration < 3; iteration++) Assert.Equal(expected, await Auxiliary(chat, 1));
        using (var response = await owner.GetAsync(path + "/worldbook-scan?expectedVersion=1&take=100"))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.DoesNotContain("PRIVATE_CHOICE_BODY", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
            Assert.Equal("matched", Assert.Single((await response.Content.ReadFromJsonAsync<TavernWorldKeywordScanResult>())!.Items, item => item.BookId == book).Status);
        }
        using (var response = await owner.PostAsJsonAsync("/api/v1/tavern/regex/test", new TestTavernRegex(chat, 1, rules.Version + 1, 0, "a+b", new(5, IsPrompt: true))))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("done", (await response.Content.ReadFromJsonAsync<TavernRegexInspection>())!.Result.Text);
        }
        var archive = await owner.GetStringAsync(path + "/archive.jsonl?expectedVersion=1");
        Assert.Equal(beforeHeader, await db.Database.SqlQuery<string>($"SELECT header_json::text AS \"Value\" FROM tavern_conversations WHERE id={chat}").SingleAsync());
        Assert.Equal(audit, await db.AuditEvents.CountAsync());
        Assert.Equal(raw, (await owner.GetFromJsonAsync<TavernPromptSettings>("/api/v1/tavern/prompts"))!.Draft.Auxiliary);
        Assert.Equal(saved, Assert.Single((await owner.GetFromJsonAsync<TavernConversationDetail>(path))!.Messages).Text);
        var copied = Guid.NewGuid(); await Import(copied, archive); Assert.Equal(expected, await Auxiliary(copied, 1));
        var detail = (await owner.GetFromJsonAsync<TavernConversationDetail>(path))!;
        var branch = Guid.NewGuid(); var checkpoint = Guid.NewGuid();
        using (var response = await owner.PutAsJsonAsync(path + $"/branches/{branch:D}", new CreateTavernBranch(1, detail.Messages[0].Id, "branch", "branch")))
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using (var response = await owner.PutAsJsonAsync(path + $"/branches/{checkpoint:D}", new CreateTavernBranch(1, detail.Messages[0].Id, "checkpoint", "checkpoint")))
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using (var response = await owner.PutAsJsonAsync(path + "/title", new RenameTavernConversation(1, "renamed"))) Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(expected, await Auxiliary(chat, 2)); Assert.Equal(expected, await Auxiliary(branch, 1)); Assert.Equal(expected, await Auxiliary(checkpoint, 1));
        // A native chat without cached metadata must retain its root seed too.
        var native = Guid.NewGuid(); var nativeBranch = Guid.NewGuid(); await Import(native, "{\"chat_metadata\":{}}\n" + JsonSerializer.Serialize(new { is_user = true, mes = saved }) + "\n");
        var nativeBefore = await Auxiliary(native, 1);
        var nativeDetail = (await owner.GetFromJsonAsync<TavernConversationDetail>($"/api/v1/ai/conversations/{native:D}"))!;
        using (var response = await owner.PutAsJsonAsync($"/api/v1/ai/conversations/{native:D}/branches/{nativeBranch:D}", new CreateTavernBranch(1, nativeDetail.Messages[0].Id, "native branch", "branch"))) Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(nativeBefore, await Auxiliary(nativeBranch, 1));
        var nativeArchive = await owner.GetStringAsync($"/api/v1/ai/conversations/{native:D}/archive.jsonl?expectedVersion=1");
        using (var exportedHeader = JsonDocument.Parse(nativeArchive.Split('\n')[0]))
            Assert.Equal(JsonValueKind.Number, exportedHeader.RootElement.GetProperty("chat_metadata").GetProperty("chat_id_hash").ValueKind);
        var roundTrip = Guid.NewGuid(); await Import(roundTrip, nativeArchive); Assert.Equal(nativeBefore, await Auxiliary(roundTrip, 1));
        using (var response = await owner.DeleteAsync($"/api/v1/ai/conversations/{native:D}?expectedVersion=1")) Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(nativeBefore, await Auxiliary(nativeBranch, 1));
        foreach (var (client, status) in new[] { (other, HttpStatusCode.NotFound), (anonymous, HttpStatusCode.Unauthorized), (denied, HttpStatusCode.Forbidden) })
        {
            using var response = await client.GetAsync(path + "/context?expectedVersion=2"); Assert.Equal(status, response.StatusCode);
            Assert.DoesNotContain(expected, await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
            using var export = await client.GetAsync(path + "/archive.jsonl?expectedVersion=2"); Assert.Equal(status, export.StatusCode);
        }
        var randomEntries = Enumerable.Range(0, 32).Select(index => new TavernWorldEntry(index,
            ["{{random:seed,absent}}"], [], "random " + index, "PRIVATE_CHOICE_BODY")).ToArray();
        using (var response = await owner.PutAsJsonAsync($"/api/v1/tavern/worldbooks/{book:D}", new SaveTavernWorldBook(1, new("random choices", "", randomEntries)))) Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var scanPath = path + "/worldbook-scan?expectedVersion=2";
        var randomFirst = (await owner.GetFromJsonAsync<TavernWorldKeywordScanResult>(scanPath + "&take=100"))!;
        Assert.Equal(32, randomFirst.Items.Length);
        var readsBefore = await db.AuditEvents.CountAsync();
        for (var offset = 0; offset < 32; offset += 4)
        {
            var page = (await owner.GetFromJsonAsync<TavernWorldKeywordScanResult>(scanPath + $"&take=4&offset={offset}&snapshot={randomFirst.SnapshotHash}"))!;
            Assert.Equal(randomFirst.SnapshotHash, page.SnapshotHash);
            Assert.Equal(randomFirst.Items.Skip(offset).Take(4), page.Items);
        }
        Assert.Equal(readsBefore, await db.AuditEvents.CountAsync());
        using (var response = await other.GetAsync(scanPath + "&snapshot=" + randomFirst.SnapshotHash)) Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        using (var response = await owner.PutAsJsonAsync($"/api/v1/tavern/worldbooks/{book:D}", new SaveTavernWorldBook(2, new("changed source", "", randomEntries)))) Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using (var response = await owner.GetAsync(scanPath + "&offset=4&snapshot=" + randomFirst.SnapshotHash)) Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var invalid = Guid.NewGuid();
        await Import(invalid, "{\"chat_metadata\":{\"chat_id_hash\":{\"toString\":1,\"retained\":\"opaque-seed\"}}}\n" + JsonSerializer.Serialize(new { is_user = true, mes = saved }) + "\n");
        using (var response = await owner.GetAsync($"/api/v1/ai/conversations/{invalid:D}/context?expectedVersion=1"))
        {
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            Assert.Equal("TAVERN_MACRO_SEED_INVALID", problem.RootElement.GetProperty("code").GetString());
            Assert.DoesNotContain("opaque-seed", problem.RootElement.GetRawText(), StringComparison.Ordinal);
        }
        Assert.Contains("opaque-seed", await owner.GetStringAsync($"/api/v1/ai/conversations/{invalid:D}/archive.jsonl?expectedVersion=1"), StringComparison.Ordinal);
        var current = (await owner.GetFromJsonAsync<TavernPromptSettings>("/api/v1/tavern/prompts"))!;
        var oversized = string.Concat(Enumerable.Repeat("{{noop}}", 1400));
        using (var response = await owner.PutAsJsonAsync("/api/v1/tavern/prompts", new SaveTavernPrompts(current.Version, current.Draft with { Main = oversized, Auxiliary = oversized, PostHistory = oversized }))) Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using (var response = await owner.GetAsync(path + "/context?expectedVersion=2"))
        {
            Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
            using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            Assert.Equal("TAVERN_MACRO_LIMIT", problem.RootElement.GetProperty("code").GetString());
        }
        Assert.Equal(oversized, (await owner.GetFromJsonAsync<TavernPromptSettings>("/api/v1/tavern/prompts"))!.Draft.Auxiliary);
        using (var response = await owner.PutAsJsonAsync("/api/v1/tavern/prompts", new SaveTavernPrompts(current.Version + 1, current.Draft))) Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(expected, await Auxiliary(chat, 2));

        async Task Import(Guid id, string jsonl)
        {
            using var response = await owner.PutAsync($"/api/v1/ai/conversations/{id:D}/archive.jsonl?characterId={role:D}", new StringContent(jsonl, Encoding.UTF8, "application/x-ndjson"));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }
        async Task<string> Auxiliary(Guid id, long version)
        {
            var context = (await owner.GetFromJsonAsync<TavernContextInspection>($"/api/v1/ai/conversations/{id:D}/context?expectedVersion={version}"))!;
            Assert.Equal(TavernIdentityMacros.Profile, context.MacroProfile);
            Assert.Equal(saved, Assert.Single(context.Items, item => item.Kind == "history").Content);
            return Assert.Single(context.Items, item => item.Kind == "prompt.auxiliary").Content;
        }
    }
}
