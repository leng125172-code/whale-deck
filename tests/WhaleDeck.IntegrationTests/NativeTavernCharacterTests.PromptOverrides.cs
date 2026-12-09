using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using WhaleDeck.Application.Services;

namespace WhaleDeck.IntegrationTests;

public sealed partial class NativeTavernCharacterTests
{
    private static async Task VerifyPromptOverrides(HttpClient owner, HttpClient second, HttpClient other)
    {
        const string endpoint = "/api/v1/tavern/prompts";
        var settings = (await owner.GetFromJsonAsync<TavernPromptSettings>(endpoint))!;
        var defaults = new TavernPromptDraft("Default main", "Auxiliary", "Default post", []);
        await SetPreferences(false, false);
        var id = Guid.NewGuid();
        var rolePath = $"/api/v1/tavern/characters/{id:D}";
        TavernCharacter role;
        using (var response = await owner.PutAsJsonAsync(rolePath, new SaveTavernCharacter(0,
            new("Override role", "Description", "", "", "", [], "", new(CreatorNotes: "NEVER_PROMPT",
                SystemPrompt: "Role {{original}} {{original}}", PostHistoryInstructions: "After {{ORIGINAL}}")))))
        {
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            role = (await response.Content.ReadFromJsonAsync<TavernCharacter>())!;
        }
        var chatPath = $"/api/v1/ai/conversations/{Guid.NewGuid():D}";
        using (var response = await owner.PutAsJsonAsync(chatPath, new CreateTavernConversation(id, "Override test")))
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var uri = chatPath + "/context?expectedVersion=1";
        using (var response = await other.GetAsync(uri)) Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        var initial = await Inspect();
        Assert.Equal("prompt.main", initial.Items[0].Kind);
        Assert.Equal("Default main", initial.Items[0].Content);
        Assert.Equal("Default post", initial.Items[^1].Content);
        await SetPreferences(true, false);
        var main = await Inspect();
        Assert.Equal("character.main-prompt", main.Items[0].Kind);
        Assert.Equal("Role Default main Default main", main.Items[0].Content);
        Assert.Equal("prompt.post-history", main.Items[^1].Kind);
        Assert.NotEqual(initial.SnapshotHash, main.SnapshotHash);
        await SetPreferences(false, true);
        var post = await Inspect();
        Assert.Equal("prompt.main", post.Items[0].Kind);
        Assert.Equal("character.post-history", post.Items[^1].Kind);
        Assert.Equal("After Default post", post.Items[^1].Content);
        await SetPreferences(true, true);
        var both = await Inspect();
        Assert.Equal("character.main-prompt", both.Items[0].Kind);
        Assert.Equal("character.post-history", both.Items[^1].Kind);
        Assert.Equal(both.Items.Sum(item => item.TextTokens), both.TextTokens);
        Assert.DoesNotContain(both.Items, item => item.Content.Contains("NEVER_PROMPT", StringComparison.Ordinal));
        await Update(new(SystemPrompt: ""));
        var clearedMain = await Inspect();
        Assert.Equal("prompt.main", clearedMain.Items[0].Kind);
        Assert.Equal("character.post-history", clearedMain.Items[^1].Kind);
        Assert.Equal(role.Version, clearedMain.CharacterVersion);
        Assert.NotEqual(both.SnapshotHash, clearedMain.SnapshotHash);
        await Update(new(PostHistoryInstructions: ""));
        var clearedBoth = await Inspect();
        Assert.Equal("Default main", clearedBoth.Items[0].Content);
        Assert.Equal("Default post", clearedBoth.Items[^1].Content);
        var template = string.Concat(Enumerable.Repeat("{{original}}", 16));
        await Update(new(SystemPrompt: template));
        defaults = defaults with { Main = new string('x', 16000) };
        await SetPreferences(true, true);
        using (var response = await owner.GetAsync(uri))
        {
            Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
            var body = await response.Content.ReadAsStringAsync();
            Assert.DoesNotContain(new string('x', 32), body, StringComparison.Ordinal);
            using var problem = JsonDocument.Parse(body);
            Assert.Equal("TAVERN_PROMPT_OVERRIDE_LIMIT", problem.RootElement.GetProperty("code").GetString());
        }
        Assert.Equal(template, (await second.GetFromJsonAsync<TavernCharacter>(rolePath))!.Draft.Metadata!.SystemPrompt);
        defaults = defaults with { Main = "Default main" };
        await SetPreferences(true, true);
        Assert.Equal(string.Concat(Enumerable.Repeat("Default main", 16)), (await Inspect()).Items[0].Content);
        foreach (var invalid in new[] { new TavernCardMetadata(SystemPrompt: new string('x', 16001)), new(PostHistoryInstructions: "bad\0text") })
        {
            using var response = await owner.PutAsJsonAsync(rolePath,
                new SaveTavernCharacter(role.Version, role.Draft with { Metadata = invalid }));
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }
        Assert.Equal(role.Version, (await second.GetFromJsonAsync<TavernCharacter>(rolePath))!.Version);
        Assert.True((await second.GetFromJsonAsync<TavernPromptSettings>(endpoint))!.Draft.PreferCharacterMain);

        async Task SetPreferences(bool main, bool post)
        {
            using var response = await owner.PutAsJsonAsync(endpoint, new SaveTavernPrompts(settings.Version,
                defaults with { PreferCharacterMain = main, PreferCharacterPostHistory = post }));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            settings = (await response.Content.ReadFromJsonAsync<TavernPromptSettings>())!;
        }
        async Task Update(TavernCardMetadata metadata)
        {
            using var response = await owner.PutAsJsonAsync(rolePath,
                new SaveTavernCharacter(role.Version, role.Draft with { Metadata = metadata }));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            role = (await response.Content.ReadFromJsonAsync<TavernCharacter>())!;
        }
        async Task<TavernContextInspection> Inspect()
        {
            var result = (await second.GetFromJsonAsync<TavernContextInspection>(uri))!;
            Assert.Equal(settings.Version, result.PromptVersion);
            return result;
        }
    }
}
