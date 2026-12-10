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
    private static readonly string[] HistoryMacroCandidates = ["other-swipe", "saved {{char}}"];

    private static async Task VerifyHistoryMacros(HttpClient owner, HttpClient secondOwner, HttpClient other,
        HttpClient anonymous, HttpClient denied, PlatformDbContext db)
    {
        var initial = (await owner.GetFromJsonAsync<TavernPromptSettings>("/api/v1/tavern/prompts"))!;
        const string query = "{{lastMessage}}|{{lastMessageId}}|{{lastUserMessage}}|{{lastCharMessage}}|{{lastSwipeId}}|{{currentSwipeId}}|{{allChatRange}}";
        using var saved = await owner.PutAsJsonAsync("/api/v1/tavern/prompts", new SaveTavernPrompts(initial.Version, initial.Draft with { Auxiliary = query }));
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var prompts = (await saved.Content.ReadFromJsonAsync<TavernPromptSettings>())!;
        var role = Guid.NewGuid(); var id = Guid.NewGuid(); var path = $"/api/v1/ai/conversations/{id:D}";
        using (var response = await owner.PutAsJsonAsync($"/api/v1/tavern/characters/{role:D}", new SaveTavernCharacter(0, new("history-role", "", "", "", "", [], ""))))
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var lines = Enumerable.Range(0, 42).Select(index => JsonSerializer.Serialize(new
        {
            is_user = index % 2 == 0,
            mes = index == 40 ? "explicitly-excluded-history" : index == 41 ? "saved {{char}}" : "history-" + index,
            extra = new { isSmallSys = index == 40 },
            swipes = index == 41 ? HistoryMacroCandidates : null,
            swipe_id = index == 41 ? (int?)1 : null
        }));
        using (var response = await owner.PutAsync(path + $"/archive.jsonl?characterId={role:D}",
            new StringContent("{\"chat_metadata\":{}}\n" + string.Join('\n', lines) + "\n", Encoding.UTF8, "application/x-ndjson")))
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var detail = (await owner.GetFromJsonAsync<TavernConversationDetail>(path))!;
        Assert.Equal(30, detail.Messages.Length); Assert.NotNull(detail.Before);
        var audit = await db.AuditEvents.CountAsync();
        var first = await Inspect(1);
        Assert.Equal("saved {{char}}|41|explicitly-excluded-history|saved {{char}}|2|2|0-41", Auxiliary(first));
        Assert.Equal(41, first.Items.Count(item => item.Kind == "history"));
        Assert.DoesNotContain(first.Items, item => item.Kind == "history" && item.Content == "explicitly-excluded-history");
        Assert.DoesNotContain(first.Items, item => item.Content.Contains("other-swipe", StringComparison.Ordinal));
        Assert.True(first.UnresolvedMacroItems > 0); // Inserted history must not rerun identity macros.
        var snapshot = (await new TavernConversationRepository(db).ReadContextAsync("tavern-http-owner", id, 1, CancellationToken.None))!;
        Assert.Equal(42, snapshot.HistoryMacros!.Count); Assert.Equal("explicitly-excluded-history", snapshot.HistoryMacros.LastUserMessage);
        Assert.Equal(audit, await db.AuditEvents.CountAsync());
        foreach (var (client, code) in new[] { (other, HttpStatusCode.NotFound), (anonymous, HttpStatusCode.Unauthorized), (denied, HttpStatusCode.Forbidden) })
        {
            using var response = await client.GetAsync(path + "/context?expectedVersion=1"); Assert.Equal(code, response.StatusCode);
            Assert.DoesNotContain("explicitly-excluded-history", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }
        var tail = detail.Messages[^1];
        using (var response = await owner.PutAsJsonAsync(path + $"/messages/{tail.Id:D}/swipe", new SelectTavernSwipe(1, 0)))
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using (var stale = await owner.GetAsync(path + "/context?expectedVersion=1")) Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        var selected = await Inspect(2); Assert.NotEqual(first.SnapshotHash, selected.SnapshotHash);
        Assert.Equal("other-swipe|41|explicitly-excluded-history|other-swipe|2|1|0-41", Auxiliary(selected));
        using (var response = await owner.PostAsJsonAsync(path + "/messages/remove", new RemoveTavernMessages(2, [tail.Id])))
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var removed = await Inspect(3);
        Assert.Equal("explicitly-excluded-history|40|explicitly-excluded-history|history-39|||0-40", Auxiliary(removed));
        using (var response = await owner.PostAsJsonAsync(path + "/messages", new AppendTavernMessage(Guid.NewGuid(), 3, "fresh")))
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var appended = await Inspect(4);
        Assert.Equal("fresh|41|fresh|history-39||NaN|0-41", Auxiliary(appended));
        Assert.NotEqual(removed.SnapshotHash, appended.SnapshotHash);
        using (var response = await owner.PutAsJsonAsync("/api/v1/tavern/prompts", new SaveTavernPrompts(prompts.Version, initial.Draft)))
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using (var response = await owner.DeleteAsync(path + "?expectedVersion=4")) Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        using (var response = await owner.DeleteAsync($"/api/v1/tavern/characters/{role:D}?expectedVersion=1")) Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);

        async Task<TavernContextInspection> Inspect(long version)
        {
            using var response = await secondOwner.GetAsync(path + "/context?expectedVersion=" + version);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode); Assert.Contains("no-store", response.Headers.CacheControl!.ToString(), StringComparison.Ordinal);
            var value = (await response.Content.ReadFromJsonAsync<TavernContextInspection>())!;
            Assert.Equal(TavernIdentityMacros.Profile, value.MacroProfile); return value;
        }
        static string Auxiliary(TavernContextInspection value) => Assert.Single(value.Items, item => item.Kind == "prompt.auxiliary").Content;
    }
}
