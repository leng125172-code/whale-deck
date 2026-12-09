using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using WhaleDeck.Application.Services;

namespace WhaleDeck.IntegrationTests;

public sealed partial class NativeTavernCharacterTests
{
    private static async Task VerifyIdentityMacros(HttpClient owner, HttpClient other, HttpClient anonymous, HttpClient denied)
    {
        const string personasPath = "/api/v1/tavern/personas";
        const string promptsPath = "/api/v1/tavern/prompts";
        const string booksPath = "/api/v1/tavern/worldbooks";
        var initialPersonas = (await owner.GetFromJsonAsync<TavernPersonaSettings>(personasPath))!;
        var persona = new TavernPersona(Guid.NewGuid(), "宏身份", "", "{{user}} likes tea", "prompt", 0, "system");
        using var savePersona = await owner.PutAsJsonAsync(personasPath, new SaveTavernPersonas(initialPersonas.Version,
            initialPersonas.Draft with { Personas = [.. initialPersonas.Draft.Personas!, persona], ActiveId = persona.Id, AutoLock = false }));
        Assert.Equal(HttpStatusCode.OK, savePersona.StatusCode);
        var identities = (await savePersona.Content.ReadFromJsonAsync<TavernPersonaSettings>())!;
        var initialPrompts = (await owner.GetFromJsonAsync<TavernPromptSettings>(promptsPath))!;
        using var savePrompt = await owner.PutAsJsonAsync(promptsPath, new SaveTavernPrompts(initialPrompts.Version,
            new("ignored-main", "{{description}} / {{persona}} / {{charVersion}} / {{creatorNotes}}", "ignored-post", [], true, true)));
        Assert.Equal(HttpStatusCode.OK, savePrompt.StatusCode);
        var prompts = (await savePrompt.Content.ReadFromJsonAsync<TavernPromptSettings>())!;
        var role = Guid.NewGuid(); var chat = Guid.NewGuid();
        // The preceding quota proof intentionally leaves all 64 slots occupied.
        // Borrow and restore one empty owned fixture instead of deleting its evidence or relaxing the quota.
        var catalog = (await owner.GetFromJsonAsync<TavernWorldBookPage>(booksPath + "?take=100"))!;
        var book = catalog.Items.First(item => item.Entries == 0 && item.Name.StartsWith("Quota ", StringComparison.Ordinal)).Id;
        var originalBook = (await owner.GetFromJsonAsync<TavernWorldBook>(booksPath + $"/{book:D}"))!;
        var rolePath = $"/api/v1/tavern/characters/{role:D}";
        using (var response = await owner.PutAsJsonAsync(rolePath, new SaveTavernCharacter(0,
            new("宏角色", "{{char}} greets {{user}}", "", "", "", [], "",
                new(SystemPrompt: "Card {{user}} {{getvar::x}}", PostHistoryInstructions: "After {{char}}",
                    CharacterVersion: "v7", CreatorNotes: "Notes {{char}}")))))
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var path = $"/api/v1/ai/conversations/{chat:D}";
        using (var response = await owner.PutAsJsonAsync(path, new CreateTavernConversation(role, "macro-chat")))
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using (var response = await owner.PostAsJsonAsync(path + "/messages", new AppendTavernMessage(Guid.NewGuid(), 1,
            "{{char}} v7", new(persona.Id, identities.Version)))) Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var query = $"?expectedVersion=2&personaId={persona.Id:D}&personaSettingsVersion={identities.Version}";
        var inspection = (await owner.GetFromJsonAsync<TavernContextInspection>(path + "/context" + query))!;
        Assert.Equal(TavernIdentityMacros.Profile, inspection.MacroProfile);
        Assert.Equal(1, inspection.UnresolvedMacroItems);
        Assert.Equal("Card 宏身份 {{getvar::x}}", Assert.Single(inspection.Items, item => item.Kind == "character.main-prompt").Content);
        Assert.Equal("宏角色 greets 宏身份 / 宏身份 likes tea / v7 / Notes 宏角色",
            Assert.Single(inspection.Items, item => item.Kind == "prompt.auxiliary").Content);
        Assert.Equal("{{char}} v7", Assert.Single(inspection.Items, item => item.Kind == "history").Content);
        Assert.Equal("宏身份 likes tea", Assert.Single(inspection.Items, item => item.Kind == "persona.description").Content);
        var storedRole = (await owner.GetFromJsonAsync<TavernCharacter>(rolePath))!;
        Assert.Equal("{{char}} greets {{user}}", storedRole.Draft.Description);
        Assert.Equal("{{user}} likes tea", (await owner.GetFromJsonAsync<TavernPersonaSettings>(personasPath))!.Draft.Personas!.Single(p => p.Id == persona.Id).Description);
        var entries = new TavernWorldEntry[] {
            new(0, ["{{user}}"], [], "user", "private macro body"),
            new(1, ["{{description}}"], ["{{char}}"], "description", "private macro body", Source: JsonSerializer.SerializeToElement(new { matchCharacterDescription = true })),
            new(2, ["{{persona}}"], [], "persona", "private macro body", Source: JsonSerializer.SerializeToElement(new { matchPersonaDescription = true })),
            new(3, ["{{char}}"], [], "history stays literal", "private macro body"),
            new(4, ["{{getvar::x}}"], [], "dynamic", "private macro body"),
            new(5, ["{{char_version}}"], [], "version", "private macro body") };
        using (var response = await owner.PutAsJsonAsync(booksPath + $"/{book:D}", new SaveTavernWorldBook(originalBook.Version, new("macro-book", "", entries))))
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using (var response = await owner.PutAsJsonAsync(booksPath + $"/bindings/chat/{chat:D}", new SaveTavernWorldBookBinding(0, 2, [book])))
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var scanResponse = await owner.GetAsync(path + "/worldbook-scan" + query + "&take=100");
        Assert.Equal(HttpStatusCode.OK, scanResponse.StatusCode);
        Assert.DoesNotContain("private macro body", await scanResponse.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        var scan = (await scanResponse.Content.ReadFromJsonAsync<TavernWorldKeywordScanResult>())!;
        Assert.Equal(["matched", "matched", "matched", "no-match", "requires-macros", "matched"], scan.Items.Where(item => item.BookId == book).Select(item => item.Status));
        foreach (var (client, code) in new[] { (other, HttpStatusCode.NotFound), (anonymous, HttpStatusCode.Unauthorized), (denied, HttpStatusCode.Forbidden) })
        {
            using var context = await client.GetAsync(path + "/context" + query); Assert.Equal(code, context.StatusCode);
            using var keywords = await client.GetAsync(path + "/worldbook-scan" + query); Assert.Equal(code, keywords.StatusCode);
        }
        using var changed = await owner.PutAsJsonAsync(personasPath, new SaveTavernPersonas(identities.Version,
            identities.Draft with { Personas = identities.Draft.Personas!.Select(p => p.Id == persona.Id ? p with { Name = "更新身份" } : p).ToArray() }));
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        var updatedIdentity = (await changed.Content.ReadFromJsonAsync<TavernPersonaSettings>())!;
        using (var stale = await owner.GetAsync(path + "/context" + query)) Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        var newQuery = $"?expectedVersion=2&personaId={persona.Id:D}&personaSettingsVersion={updatedIdentity.Version}";
        var updated = (await owner.GetFromJsonAsync<TavernContextInspection>(path + "/context" + newQuery))!;
        Assert.NotEqual(inspection.SnapshotHash, updated.SnapshotHash);
        Assert.Equal("Card 更新身份 {{getvar::x}}", Assert.Single(updated.Items, item => item.Kind == "character.main-prompt").Content);
        var history = Assert.Single(updated.Items, item => item.Kind == "history");
        Assert.Equal("宏身份", history.Name); Assert.Equal("{{char}} v7", history.Content);
        using (var stale = await owner.GetAsync(path + "/worldbook-scan" + newQuery + "&snapshot=" + scan.SnapshotHash))
            Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        var nextScan = (await owner.GetFromJsonAsync<TavernWorldKeywordScanResult>(path + "/worldbook-scan" + newQuery + "&take=100"))!;
        Assert.Equal("no-match", Assert.Single(nextScan.Items, item => item.BookId == book && item.Uid == 0).Status);
        using (var response = await owner.PutAsJsonAsync(booksPath + $"/{book:D}", new SaveTavernWorldBook(originalBook.Version + 1, originalBook.Draft)))
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using (var response = await owner.PutAsJsonAsync(promptsPath, new SaveTavernPrompts(prompts.Version, initialPrompts.Draft)))
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        // Normal saving prunes stale references from earlier deleted-role fixtures; never reintroduce them on cleanup.
        var restore = initialPersonas.Draft with { CharacterConnections = identities.Draft.CharacterConnections };
        using (var response = await owner.PutAsJsonAsync(personasPath, new SaveTavernPersonas(updatedIdentity.Version, restore)))
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }
}
