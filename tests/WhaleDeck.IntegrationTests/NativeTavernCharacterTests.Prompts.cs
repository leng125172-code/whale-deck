using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using WhaleDeck.Application.Services;
using WhaleDeck.Infrastructure.Persistence;

namespace WhaleDeck.IntegrationTests;

public sealed partial class NativeTavernCharacterTests
{
    private static async Task VerifyPrompts(HttpClient owner, HttpClient second, HttpClient other,
        HttpClient anonymous, HttpClient denied)
    {
        const string endpoint = "/api/v1/tavern/prompts";
        using (var response = await anonymous.GetAsync(endpoint)) Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        using (var response = await denied.GetAsync(endpoint)) Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        var initial = (await owner.GetFromJsonAsync<TavernPromptSettings>(endpoint))!;
        Assert.Equal(0, initial.Version);
        var role = Guid.NewGuid();
        using (var response = await owner.PutAsJsonAsync($"/api/v1/tavern/characters/{role:D}",
            new SaveTavernCharacter(0, new("Prompt role", "Description", "", "", "", [], ""))))
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var chat = Guid.NewGuid();
        var path = $"/api/v1/ai/conversations/{chat:D}";
        using (var response = await owner.PutAsJsonAsync(path, new CreateTavernConversation(role, "Prompt test")))
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        foreach (var (text, version) in new[] { ("First", 1L), ("Last", 2L) })
        {
            using var response = await owner.PostAsJsonAsync(path + "/messages", new AppendTavernMessage(Guid.NewGuid(), version, text));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }
        var a = new TavernPromptModule(Guid.NewGuid(), "same-depth-a", "Depth A", "user", 1, true, ["normal"]);
        var b = new TavernPromptModule(Guid.NewGuid(), "same-depth-b", "Depth B", "assistant", 1, true, ["normal"]);
        var end = new TavernPromptModule(Guid.NewGuid(), "end", "End", "system", 0, true, ["normal"]);
        var start = new TavernPromptModule(Guid.NewGuid(), "start", "Start", "system", 10000, true, ["normal"]);
        var disabled = new TavernPromptModule(Guid.NewGuid(), "disabled", "DISABLED_PRIVATE", "system", 0, false, ["normal"]);
        var conditional = new TavernPromptModule(Guid.NewGuid(), "continue-only", "CONTINUE_ONLY", "assistant", 0, true, ["continue"]);
        var draft = new TavernPromptDraft("Main", "Auxiliary", "After", [a, b, end, start, disabled, conditional]);
        using (var crossOrigin = new HttpRequestMessage(HttpMethod.Put, endpoint) { Content = JsonContent.Create(new SaveTavernPrompts(0, draft)) })
        {
            crossOrigin.Headers.Add("Origin", "http://other.example");
            using var response = await owner.SendAsync(crossOrigin);
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }
        var csrf = owner.DefaultRequestHeaders.GetValues(CsrfHeader).Single();
        owner.DefaultRequestHeaders.Remove(CsrfHeader);
        try
        {
            using var response = await owner.PutAsJsonAsync(endpoint, new SaveTavernPrompts(0, draft));
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }
        finally { owner.DefaultRequestHeaders.Add(CsrfHeader, csrf); }
        using (var response = await owner.PutAsJsonAsync(endpoint, new SaveTavernPrompts(0, draft)))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Contains("no-store", response.Headers.CacheControl!.ToString(), StringComparison.Ordinal);
            Assert.Equal(1, (await response.Content.ReadFromJsonAsync<TavernPromptSettings>())!.Version);
        }
        var saved = (await second.GetFromJsonAsync<TavernPromptSettings>(endpoint))!;
        Assert.Equal(JsonSerializer.Serialize(draft), JsonSerializer.Serialize(saved.Draft));
        var isolated = (await other.GetFromJsonAsync<TavernPromptSettings>(endpoint))!;
        Assert.Equal(0, isolated.Version);
        Assert.Equal("", isolated.Draft.Main);
        var uri = path + "/context?expectedVersion=3";
        var normal = (await second.GetFromJsonAsync<TavernContextInspection>(uri))!;
        Assert.Equal(1, normal.PromptVersion);
        Assert.Equal("normal", normal.GenerationMode);
        Assert.Equal(["Main", "Prompt role", "Description", "Auxiliary", "Start", "First", "Depth A", "Depth B", "Last", "End", "After"],
            normal.Items.Select(item => item.Content));
        Assert.Equal("user", normal.Items[6].Role);
        Assert.Equal("assistant", normal.Items[7].Role);
        Assert.Equal("same-depth-a", normal.Items[6].Name);
        var continued = (await second.GetFromJsonAsync<TavernContextInspection>(uri + "&generationMode=continue"))!;
        Assert.Equal(["Main", "Prompt role", "Description", "Auxiliary", "First", "Last", "CONTINUE_ONLY", "After"],
            continued.Items.Select(item => item.Content));
        Assert.NotEqual(normal.SnapshotHash, continued.SnapshotHash);
        Assert.Equal(continued.Items.Sum(item => item.TextTokens), continued.TextTokens);
        using (var response = await owner.GetAsync(uri + "&generationMode=other")) Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        foreach (var invalid in new[]
        {
            draft with { Modules = [a, a] }, draft with { Main = new string('x', 16001) },
            draft with { Modules = [a with { Role = "tool" }] }, draft with { Modules = [a with { Depth = -1 }] },
            draft with { Modules = [a with { Triggers = ["other"] }] }, draft with { Modules = [a with { Triggers = [] }] },
            draft with { Modules = [a with { Triggers = ["normal", "normal"] }] }, draft with { Modules = [a with { Id = Guid.Empty }] },
            draft with { Modules = null }, draft with { Main = "invalid\0private" },
            draft with { Modules = Enumerable.Range(0, 65).Select(_ => a with { Id = Guid.NewGuid() }).ToArray() },
            draft with { Modules = Enumerable.Range(0, 64).Select(_ => a with { Id = Guid.NewGuid(), Content = new string('x', 16000) }).ToArray() }
        })
        {
            using var response = await owner.PutAsJsonAsync(endpoint, new SaveTavernPrompts(1, invalid));
            Assert.Contains(response.StatusCode, new[] { HttpStatusCode.BadRequest, HttpStatusCode.RequestEntityTooLarge });
        }
        Assert.Equal(1, (await second.GetFromJsonAsync<TavernPromptSettings>(endpoint))!.Version);
        using (var response = await second.PutAsJsonAsync(endpoint, new SaveTavernPrompts(0, draft)))
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        using (var response = await owner.PutAsJsonAsync(endpoint, new SaveTavernPrompts(1, draft with { Modules = [b, a] })))
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var reordered = (await second.GetFromJsonAsync<TavernContextInspection>(uri))!;
        Assert.Equal(2, reordered.PromptVersion);
        Assert.Equal(["Depth B", "Depth A"], reordered.Items.Where(item => item.Kind == "prompt.module").Select(item => item.Content));
        Assert.NotEqual(normal.SnapshotHash, reordered.SnapshotHash);
        var competing = await Task.WhenAll(
            owner.PutAsJsonAsync(endpoint, new SaveTavernPrompts(2, draft with { Main = "First writer" })),
            second.PutAsJsonAsync(endpoint, new SaveTavernPrompts(2, draft with { Main = "Second writer" })));
        try
        {
            Assert.Single(competing, response => response.StatusCode == HttpStatusCode.OK);
            Assert.Single(competing, response => response.StatusCode == HttpStatusCode.Conflict);
        }
        finally { foreach (var response in competing) response.Dispose(); }
        var final = (await second.GetFromJsonAsync<TavernPromptSettings>(endpoint))!;
        Assert.Equal(3, final.Version);
        Assert.True(final.Draft.Main is "First writer" or "Second writer");
        foreach (var mode in new[] { "normal", "continue", "impersonate", "swipe", "regenerate", "quiet" })
        {
            var inspected = (await second.GetFromJsonAsync<TavernContextInspection>(uri + "&generationMode=" + mode))!;
            Assert.Equal(mode, inspected.GenerationMode);
            Assert.Equal(3, inspected.PromptVersion);
            Assert.Equal(mode == "normal" ? 4 : mode == "continue" ? 1 : 0,
                inspected.Items.Count(item => item.Kind == "prompt.module"));
        }
        await using var db = new PlatformDbContext(new DbContextOptionsBuilder<PlatformDbContext>().UseNpgsql(Connection()).Options);
        const string subject = "tavern-http-owner";
        var original = await db.Database.SqlQuery<string>($"SELECT settings_json::text AS \"Value\" FROM tavern_prompt_settings WHERE owner_subject={subject}").SingleAsync();
        var oversized = JsonSerializer.Serialize(final.Draft with { Main = "PRIVATE_PROMPT_CANARY" + new string('x', TavernPrompts.MaximumStoredBytes) });
        try
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE tavern_prompt_settings SET settings_json=CAST({oversized} AS jsonb) WHERE owner_subject={subject}");
            foreach (var route in new[] { endpoint, uri })
            {
                using var response = await owner.GetAsync(route);
                Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
                var body = await response.Content.ReadAsStringAsync();
                Assert.Contains("TAVERN_PROMPT_LIMIT", body, StringComparison.Ordinal);
                Assert.DoesNotContain("PRIVATE_PROMPT_CANARY", body, StringComparison.Ordinal);
            }
            Assert.Equal(0, (await other.GetFromJsonAsync<TavernPromptSettings>(endpoint))!.Version);
        }
        finally
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE tavern_prompt_settings SET settings_json=CAST({original} AS jsonb) WHERE owner_subject={subject}");
        }
        Assert.Equal(JsonSerializer.Serialize(final), JsonSerializer.Serialize((await second.GetFromJsonAsync<TavernPromptSettings>(endpoint))!));
    }
}
