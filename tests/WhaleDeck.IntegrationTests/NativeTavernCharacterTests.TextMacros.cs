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
    private static async Task VerifyTextMacros(HttpClient owner, HttpClient other, HttpClient anonymous,
        HttpClient denied, PlatformDbContext db)
    {
        const string rawAuxiliary = "A{{newline}}{{trim}}{{newline}}B|{{reverse:ab😀}}|{{//hidden\r\nx}}|{{noop}}|{{lastMessage}}";
        const string rawMessage = "seed saved{{reverse:xy}}/{{noop}}/{{char}}/{{//hidden}}";
        const string expected = "AB|😀ba|||seed savedyx/{{noop}}/{{char}}/";
        var role = Guid.NewGuid(); var chat = Guid.NewGuid(); var book = Guid.NewGuid();
        var rolePath = $"/api/v1/tavern/characters/{role:D}"; var chatPath = $"/api/v1/ai/conversations/{chat:D}";
        const string promptsPath = "/api/v1/tavern/prompts";
        var initial = (await owner.GetFromJsonAsync<TavernPromptSettings>(promptsPath))!;
        using (var response = await owner.PutAsJsonAsync(promptsPath, new SaveTavernPrompts(initial.Version, initial.Draft with { Auxiliary = rawAuxiliary })))
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using (var response = await owner.PutAsJsonAsync(rolePath, new SaveTavernCharacter(0, new("text role", "", "", "", "", [], ""))))
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var archive = "{\"chat_metadata\":{}}\n" + JsonSerializer.Serialize(new { is_user = true, mes = rawMessage }) + "\n";
        using (var response = await owner.PutAsync(chatPath + $"/archive.jsonl?characterId={role:D}", new StringContent(archive, Encoding.UTF8, "application/x-ndjson")))
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var entries = new TavernWorldEntry[]
        {
            new(0, ["{{reverse:dees}}"], [], "reverse", "private text macro body"),
            new(1, ["se{{//ignored}}ed"], [], "comment", "private text macro body")
        };
        using (var response = await owner.PutAsJsonAsync($"/api/v1/tavern/worldbooks/{book:D}", new SaveTavernWorldBook(0, new("text macros", "", entries))))
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using (var response = await owner.PutAsJsonAsync($"/api/v1/tavern/worldbooks/bindings/chat/{chat:D}", new SaveTavernWorldBookBinding(0, 1, [book])))
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var globalPath = "/api/v1/tavern/regex/" + Guid.Empty.ToString("D");
        var initialRules = (await owner.GetFromJsonAsync<TavernRegexSettings>(globalPath))!;
        var rule = new TavernRegexScript("text-macro-rule", "text macro", "/{{reverse:a+b}}/g", "{{reverse:dees}}", [], [5], PromptOnly: true, SubstituteRegex: 2);
        using (var response = await owner.PutAsJsonAsync(globalPath, new SaveTavernRegexSettings(initialRules.Version, true, [rule])))
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var auditBefore = await db.AuditEvents.CountAsync();
        using var contextResponse = await owner.GetAsync(chatPath + "/context?expectedVersion=1");
        Assert.Equal(HttpStatusCode.OK, contextResponse.StatusCode);
        var context = (await contextResponse.Content.ReadFromJsonAsync<TavernContextInspection>())!;
        Assert.Equal(TavernIdentityMacros.Profile, context.MacroProfile);
        Assert.Equal(expected, Assert.Single(context.Items, item => item.Kind == "prompt.auxiliary").Content);
        Assert.Equal(rawMessage, Assert.Single(context.Items, item => item.Kind == "history").Content);
        Assert.Equal(1, context.UnresolvedMacroItems); // Earlier passes do not rerun on inserted history.
        using var scanResponse = await owner.GetAsync(chatPath + "/worldbook-scan?expectedVersion=1&take=100");
        Assert.Equal(HttpStatusCode.OK, scanResponse.StatusCode);
        Assert.DoesNotContain("private text macro body", await scanResponse.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        var scan = (await scanResponse.Content.ReadFromJsonAsync<TavernWorldKeywordScanResult>())!;
        Assert.Equal(2, scan.Items.Count(item => item.BookId == book && item.Status == "matched"));
        var test = new TestTavernRegex(chat, 1, initialRules.Version + 1, 0, "b+a", new(5, IsPrompt: true));
        using (var response = await owner.PostAsJsonAsync("/api/v1/tavern/regex/test", test))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var inspected = (await response.Content.ReadFromJsonAsync<TavernRegexInspection>())!;
            Assert.Equal("seed", inspected.Result.Text); Assert.False(inspected.Persisted);
        }
        Assert.Equal(auditBefore, await db.AuditEvents.CountAsync());
        Assert.Equal(rawAuxiliary, (await owner.GetFromJsonAsync<TavernPromptSettings>(promptsPath))!.Draft.Auxiliary);
        Assert.Equal(rawMessage, Assert.Single((await owner.GetFromJsonAsync<TavernConversationDetail>(chatPath))!.Messages).Text);
        var stored = (await owner.GetFromJsonAsync<TavernWorldBook>($"/api/v1/tavern/worldbooks/{book:D}"))!;
        Assert.Equal("{{reverse:dees}}", stored.Draft.Entries![0].Keys![0]);
        foreach (var (client, status) in new[] { (other, HttpStatusCode.NotFound), (anonymous, HttpStatusCode.Unauthorized), (denied, HttpStatusCode.Forbidden) })
        {
            using var hidden = await client.GetAsync(chatPath + "/context?expectedVersion=1"); Assert.Equal(status, hidden.StatusCode);
            using var hiddenScan = await client.GetAsync(chatPath + "/worldbook-scan?expectedVersion=1"); Assert.Equal(status, hiddenScan.StatusCode);
            Assert.DoesNotContain("savedyx", await hidden.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }
    }
}
