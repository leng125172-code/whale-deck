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
    private static readonly string[] ContextSwipes = ["Hello world", "Alternative", "", "UNSELECTED_NOT_IN_CONTEXT"];

    private static async Task VerifyContext(HttpClient owner, HttpClient secondSession, HttpClient other,
        HttpClient anonymous, HttpClient denied, PlatformDbContext db)
    {
        var role = Guid.NewGuid();
        var id = Guid.NewGuid();
        var path = $"/api/v1/ai/conversations/{id:D}";
        var uri = path + "/context?expectedVersion=1";
        using (var response = await owner.PutAsJsonAsync($"/api/v1/tavern/characters/{role:D}",
            new SaveTavernCharacter(0, new("Role", "Hello world", "", "", "must-not-add-greeting", [], "",
                new(CreatorNotes: "CREATOR_NOTE_NOT_IN_CONTEXT")))))
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var lines = Enumerable.Range(0, 35).Select(index => JsonSerializer.Serialize(new
        {
            is_user = index % 2 == 0,
            mes = index == 10 ? "EXCLUDED_SECRET_NOT_IN_CONTEXT" : "Hello world",
            extra = new { isSmallSys = index == 10 },
            swipes = index == 1 ? ContextSwipes : null,
            swipe_id = 0
        }));
        using (var response = await owner.PutAsync(path + $"/archive.jsonl?characterId={role:D}",
            new StringContent("{\"chat_metadata\":{}}\n" + string.Join('\n', lines) + "\n", Encoding.UTF8, "application/x-ndjson")))
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using (var response = await anonymous.GetAsync(uri)) Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        using (var response = await denied.GetAsync(uri)) Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        using (var response = await other.GetAsync(uri)) Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        var inspected = await Inspect(uri);
        Assert.Equal(1, inspected.ConversationVersion);
        Assert.Equal(1, inspected.CharacterVersion);
        Assert.Equal(1, inspected.ExcludedMessages);
        Assert.Equal(36, inspected.Items.Length);
        Assert.Equal(71, inspected.TextTokens);
        Assert.Equal(34, inspected.Items.Count(item => item.Kind == "history"));
        Assert.Equal("system", inspected.Items[0].Role);
        Assert.Equal("user", inspected.Items[2].Role);
        Assert.Equal("assistant", inspected.Items[3].Role);
        Assert.Equal(64, inspected.SnapshotHash.Length);
        var serialized = JsonSerializer.Serialize(inspected);
        foreach (var excluded in new[] { "CREATOR_NOTE_NOT_IN_CONTEXT", "EXCLUDED_SECRET_NOT_IN_CONTEXT", "UNSELECTED_NOT_IN_CONTEXT", "must-not-add-greeting" })
            Assert.DoesNotContain(excluded, serialized, StringComparison.Ordinal);
        var earlier = (await owner.GetFromJsonAsync<TavernConversationDetail>(path + "?before=6&version=1"))!;
        Assert.Equal(earlier.Messages[0].Id, inspected.Items[2].MessageId);
        var exceeded = await Inspect(uri + "&maximumTextTokens=70");
        Assert.False(exceeded.FitsTextBudget);
        Assert.Equal(inspected.SnapshotHash, exceeded.SnapshotHash);
        Assert.True((await Inspect(uri + "&maximumTextTokens=71")).FitsTextBudget);
        var otherEncoding = await Inspect(uri + "&tokenizer=o200k_base");
        Assert.Equal(71, otherEncoding.TextTokens);
        Assert.NotEqual(inspected.SnapshotHash, otherEncoding.SnapshotHash);
        foreach (var invalid in new[] { "&maximumTextTokens=0", "&maximumTextTokens=1000001", "&tokenizer=unknown" })
        {
            using var response = await owner.GetAsync(uri + invalid);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }
        using (var response = await owner.PutAsJsonAsync($"/api/v1/tavern/characters/{role:D}",
            new SaveTavernCharacter(1, new("Role", "Changed", "", "", "", [], ""))))
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var updatedRole = await Inspect(uri);
        Assert.Equal(2, updatedRole.CharacterVersion);
        Assert.NotEqual(inspected.SnapshotHash, updatedRole.SnapshotHash);
        var messageId = earlier.Messages[1].Id;
        using (var response = await owner.PutAsJsonAsync(path + $"/messages/{messageId:D}/swipe", new SelectTavernSwipe(1, 1)))
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using (var response = await owner.GetAsync(uri)) Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var selected = await Inspect(path + "/context?expectedVersion=2");
        Assert.Equal("Alternative", selected.Items.Single(item => item.MessageId == messageId).Content);
        Assert.NotEqual(updatedRole.SnapshotHash, selected.SnapshotHash);
        using (var response = await owner.PutAsJsonAsync(path + $"/messages/{messageId:D}/swipe", new SelectTavernSwipe(2, 2)))
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var blank = (await Inspect(path + "/context?expectedVersion=3")).Items.Single(item => item.MessageId == messageId);
        Assert.Equal("", blank.Content);
        Assert.Equal(0, blank.TextTokens);
        await Limit(10001, "");
        await Limit(1050, new string('x', 16000));
        using (var response = await owner.DeleteAsync($"/api/v1/tavern/characters/{role:D}?expectedVersion=2"))
            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        using (var response = await owner.GetAsync(path)) Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using (var response = await owner.GetAsync(path + "/context?expectedVersion=3"))
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        using (var response = await owner.DeleteAsync(path + "?expectedVersion=3"))
            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        using (var response = await owner.GetAsync(path + "/context?expectedVersion=3"))
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);

        async Task<TavernContextInspection> Inspect(string url)
        {
            using var response = await secondSession.GetAsync(url);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Contains("no-store", response.Headers.CacheControl!.ToString(), StringComparison.Ordinal);
            return (await response.Content.ReadFromJsonAsync<TavernContextInspection>())!;
        }
        async Task Limit(int count, string text)
        {
            var limitId = Guid.NewGuid();
            var limitPath = $"/api/v1/ai/conversations/{limitId:D}";
            using (var response = await owner.PutAsJsonAsync(limitPath, new CreateTavernConversation(role, "上下文限制测试")))
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO tavern_messages
                    (owner_subject, conversation_id, id, position, speaker, text, excluded, deleted, created_at_utc, updated_at_utc)
                SELECT 'tavern-http-owner', {limitId}, gen_random_uuid(), position, 'user', {text}, false, false, now(), now()
                FROM generate_series(1, {count}) AS position
                """);
            using (var response = await owner.GetAsync(limitPath + "/context?expectedVersion=1"))
            {
                Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
                Assert.DoesNotContain(text.Length > 32 ? text[..32] : "fixture-private-value", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
            }
            using (var response = await owner.DeleteAsync(limitPath + "?expectedVersion=1"))
                Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        }
    }
}
