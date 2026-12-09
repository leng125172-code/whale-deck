using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using WhaleDeck.Application.Services;
using WhaleDeck.Infrastructure.Persistence;

namespace WhaleDeck.IntegrationTests;

public sealed partial class NativeTavernCharacterTests
{
    private static async Task VerifyConversations(HttpClient owner, HttpClient secondSession, HttpClient other, HttpClient denied,
        HttpClient anonymous, PlatformDbContext db)
    {
        const string endpoint = "/api/v1/ai/conversations";
        const string roleEndpoint = "/api/v1/tavern/characters";
        const string body = "私有正文 **强调**\n\n```text\n你好\n```";
        var role = Guid.NewGuid();
        var id = Guid.NewGuid();
        var secondId = Guid.NewGuid();
        var path = $"{endpoint}/{id:D}";
        var secondPath = $"{endpoint}/{secondId:D}";
        var messages = path + "/messages";
        var start = new CreateTavernConversation(role, "私有档案");
        var list = $"{endpoint}?characterId={role:D}";
        var statsPath = $"{roleEndpoint}/{role:D}/chat-statistics";

        using (var response = await owner.PutAsJsonAsync($"{roleEndpoint}/{role:D}",
            new SaveTavernCharacter(0, new("岸边旅人", "", "", "", "欢迎回来", [], ""))))
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using (var response = await anonymous.GetAsync(list))
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        using (var response = await denied.GetAsync(list))
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        var created = await Save(owner.PutAsJsonAsync(path, start));
        Assert.Equal(1, created.Version);
        Assert.Equal(created, await Save(owner.PutAsJsonAsync(path, start)));
        await Save(owner.PutAsJsonAsync(secondPath, start with { Title = "另一个档案" }));
        var inactiveRole = Guid.NewGuid();
        var recentRole = Guid.NewGuid();
        foreach (var (roleId, name) in new[] { (recentRole, "岸边旅人 B"), (inactiveRole, "岸边旅人 C") })
        {
            using var added = await owner.PutAsJsonAsync($"{roleEndpoint}/{roleId:D}",
                new SaveTavernCharacter(0, new(name, "", "", "", "", [], "")));
            Assert.Equal(HttpStatusCode.Created, added.StatusCode);
        }
        var deletedArchive = await Save(owner.PutAsJsonAsync($"{endpoint}/{Guid.NewGuid():D}", start with { Title = "临时档案" }));
        using (var response = await owner.DeleteAsync($"{endpoint}/{deletedArchive.Id:D}?expectedVersion={deletedArchive.Version}"))
            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        var recent = await Save(owner.PutAsJsonAsync($"{endpoint}/{Guid.NewGuid():D}", new CreateTavernConversation(recentRole, "最近创建")));
        var summary = (await owner.GetFromJsonAsync<TavernCharacterChatStatistics>(statsPath))!;
        Assert.Equal(2, summary.Conversations);
        Assert.True(summary.LastActivityAtUtc < recent.CreatedAtUtc);
        var least = await Ranked("least-chats", 0);
        Assert.Equal(inactiveRole, Assert.Single(least.Items).Id);
        Assert.Equal(new TavernCharacterChatStatistics(0, null), least.Items[0].ChatStatistics);
        var most = await Ranked("most-chats", 0);
        Assert.Equal(role, Assert.Single(most.Items).Id);
        Assert.Equal(1, most.NextOffset);
        Assert.Equal(recentRole, Assert.Single((await Ranked("most-chats", most.NextOffset!.Value)).Items).Id);
        Assert.Equal(recentRole, Assert.Single((await Ranked("recent-chats", 0)).Items).Id);
        Assert.Equal(2, (await owner.GetFromJsonAsync<TavernConversationPage>(list))!.Items.Length);
        Assert.Empty((await other.GetFromJsonAsync<TavernConversationPage>(list))!.Items);
        using (var response = await other.GetAsync(path))
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        using (var response = await other.GetAsync(statsPath))
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        var peerCsrf = (await other.GetFromJsonAsync<CsrfToken>("/test/csrf"))!;
        using (var crossOwner = new HttpRequestMessage(HttpMethod.Put, $"{endpoint}/{Guid.NewGuid():D}")
        {
            Content = JsonContent.Create(start)
        })
        {
            crossOwner.Headers.Add("Origin", other.BaseAddress!.GetLeftPart(UriPartial.Authority));
            crossOwner.Headers.Add(CsrfHeader, peerCsrf.Token);
            using var response = await other.SendAsync(crossOwner);
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }
        var greeting = Assert.Single((await Read()).Messages);
        Assert.Equal("欢迎回来", greeting.Text);
        Assert.Equal("character", greeting.Speaker);
        using (var owned = await owner.GetAsync(path))
            Assert.Contains("no-store", owned.Headers.CacheControl!.ToString(), StringComparison.Ordinal);

        var firstSend = new AppendTavernMessage(Guid.NewGuid(), created.Version, body);
        var secondSend = new AppendTavernMessage(Guid.NewGuid(), created.Version, "同期文本");
        var race = await Task.WhenAll(owner.PostAsJsonAsync(messages, firstSend), secondSession.PostAsJsonAsync(messages, secondSend));
        AppendTavernMessage winner;
        TavernConversation chat;
        try
        {
            Assert.Single(race, response => response.StatusCode == HttpStatusCode.Conflict);
            var success = Assert.Single(race, response => response.StatusCode == HttpStatusCode.OK);
            winner = success == race[0] ? firstSend : secondSend;
            chat = (await success.Content.ReadFromJsonAsync<TavernConversation>())!;
        }
        finally
        {
            foreach (var response in race) response.Dispose();
        }
        Assert.Equal(chat.Version, (await Save(owner.PostAsJsonAsync(messages, winner))).Version);
        Assert.Equal(role, Assert.Single((await Ranked("recent-chats", 0)).Items).Id);
        var transcript = await Read();
        Assert.Equal([greeting.Id, winner.Id], transcript.Messages.Select(item => item.Id));
        Assert.Equal(winner.Text, transcript.Messages[1].Text);
        Assert.Equal("user", transcript.Messages[1].Speaker);

        var duplicate = Guid.NewGuid();
        var copy = new CopyTavernMessage(duplicate, chat.Version);
        chat = await Save(owner.PostAsJsonAsync($"{messages}/{greeting.Id:D}/copies", copy));
        Assert.Equal(chat.Version, (await Save(owner.PostAsJsonAsync($"{messages}/{greeting.Id:D}/copies", copy))).Version);
        Assert.Equal([greeting.Id, duplicate, winner.Id], (await Read()).Messages.Select(item => item.Id));
        chat = await Save(owner.PutAsJsonAsync($"{messages}/{duplicate:D}", new EditTavernMessage(chat.Version, body, true)));
        chat = await Save(owner.PostAsJsonAsync($"{messages}/{duplicate:D}/move", new MoveTavernMessage(chat.Version, "down")));
        transcript = await Read();
        Assert.Equal([greeting.Id, winner.Id, duplicate], transcript.Messages.Select(item => item.Id));
        Assert.True(transcript.Messages[2].Excluded);
        Assert.Equal(body, transcript.Messages[2].Text);

        var unrelated = Assert.Single((await owner.GetFromJsonAsync<TavernConversationDetail>(secondPath))!.Messages);
        using (var rejected = await owner.PostAsJsonAsync(messages + "/remove", new RemoveTavernMessages(chat.Version, [duplicate, unrelated.Id])))
            Assert.Equal(HttpStatusCode.NotFound, rejected.StatusCode);
        Assert.Contains((await Read()).Messages, row => row.Id == duplicate);
        chat = await Save(owner.PostAsJsonAsync(messages + "/remove", new RemoveTavernMessages(chat.Version, [greeting.Id, duplicate])));
        Assert.Equal(winner.Id, Assert.Single((await Read()).Messages).Id);
        using (var late = await owner.PostAsJsonAsync(messages, new AppendTavernMessage(duplicate, chat.Version, "过期的写入")))
            Assert.Equal(HttpStatusCode.Conflict, late.StatusCode);

        for (var index = 0; index < 30; index++)
            chat = await Save(owner.PostAsJsonAsync(messages, new AppendTavernMessage(Guid.NewGuid(), chat.Version, $"第 {index + 1} 条")));
        transcript = await Read();
        Assert.Equal(30, transcript.Messages.Length);
        Assert.True(transcript.Before.HasValue);
        var olderPath = $"{path}?before={transcript.Before}&version={chat.Version}";
        var remaining = (await secondSession.GetFromJsonAsync<TavernConversationDetail>(olderPath))!;
        Assert.Equal(winner.Id, Assert.Single(remaining.Messages).Id);
        chat = await Save(owner.PutAsJsonAsync(path + "/title", new RenameTavernConversation(chat.Version, "已改名")));
        using (var oldPage = await owner.GetAsync(olderPath))
            Assert.Equal(HttpStatusCode.Conflict, oldPage.StatusCode);
        Assert.Equal("已改名", (await secondSession.GetFromJsonAsync<TavernConversationDetail>(path))!.Conversation.Title);
        var exportPath = $"{path}/transcript.txt?expectedVersion={chat.Version}";
        using (var exported = await owner.GetAsync(exportPath))
        {
            Assert.Equal(HttpStatusCode.OK, exported.StatusCode);
            Assert.Equal("text/plain", exported.Content.Headers.ContentType!.MediaType);
            Assert.Equal("utf-8", exported.Content.Headers.ContentType.CharSet);
            Assert.Equal($"tavern-chat-{id:D}.txt", exported.Content.Headers.ContentDisposition!.FileNameStar);
            Assert.Contains("no-store", exported.Headers.CacheControl!.ToString(), StringComparison.Ordinal);
            var text = await exported.Content.ReadAsStringAsync();
            Assert.StartsWith("已改名\n\n我\n" + winner.Text, text, StringComparison.Ordinal);
            Assert.Contains("第 1 条\n\n", text, StringComparison.Ordinal);
            Assert.EndsWith("第 30 条\n\n", text, StringComparison.Ordinal);
            Assert.DoesNotContain("欢迎回来", text, StringComparison.Ordinal);
        }
        using (var stale = await owner.GetAsync($"{path}/transcript.txt?expectedVersion=1"))
            Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        using (var deniedExport = await other.GetAsync(exportPath))
            Assert.Equal(HttpStatusCode.NotFound, deniedExport.StatusCode);
        using (var deniedExport = await denied.GetAsync(exportPath))
            Assert.Equal(HttpStatusCode.Forbidden, deniedExport.StatusCode);
        using (var deniedExport = await anonymous.GetAsync(exportPath))
            Assert.Equal(HttpStatusCode.Unauthorized, deniedExport.StatusCode);
        var largeId = Guid.NewGuid();
        await Save(owner.PutAsJsonAsync($"{endpoint}/{largeId:D}", start with { Title = "大档案" }));
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO tavern_messages (owner_subject, conversation_id, id, position, speaker, text,
                excluded, deleted, created_at_utc, updated_at_utc)
            SELECT 'tavern-http-owner', {largeId}, gen_random_uuid(), entry + 1, 'user', repeat('中', 16000),
                false, false, now(), now()
            FROM generate_series(1, 400) entry
            """);
        using (var oversized = await owner.GetAsync($"{endpoint}/{largeId:D}/transcript.txt?expectedVersion=1"))
            Assert.Equal(HttpStatusCode.RequestEntityTooLarge, oversized.StatusCode);
        using (var cleanup = await owner.DeleteAsync($"{endpoint}/{largeId:D}?expectedVersion=1"))
            Assert.Equal(HttpStatusCode.NoContent, cleanup.StatusCode);

        const string peer = "tavern-http-other";
        var databaseRejectsForeignOwner = await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO tavern_messages (owner_subject, conversation_id, id, position, speaker, text, excluded, deleted, created_at_utc, updated_at_utc)
            VALUES ({peer}, {id}, {Guid.NewGuid()}, 1, 'user', 'cross owner', false, false, now(), now())
            """));
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, databaseRejectsForeignOwner.SqlState);
        using (var removeRole = await owner.DeleteAsync($"{roleEndpoint}/{role:D}?expectedVersion=1"))
            Assert.Equal(HttpStatusCode.NoContent, removeRole.StatusCode);
        Assert.Equal("岸边旅人", (await Read()).Conversation.CharacterName);
        using (var delete = await owner.DeleteAsync($"{path}?expectedVersion={chat.Version}"))
            Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);
        using (var removed = await secondSession.GetAsync(path))
            Assert.Equal(HttpStatusCode.NotFound, removed.StatusCode);
        using (var removedExport = await owner.GetAsync(exportPath))
            Assert.Equal(HttpStatusCode.NotFound, removedExport.StatusCode);
        using (var revive = await owner.PutAsJsonAsync(path, start))
            Assert.Equal(HttpStatusCode.Conflict, revive.StatusCode);
        Assert.Equal(secondId, Assert.Single((await owner.GetFromJsonAsync<TavernConversationPage>(list))!.Items).Id);
        Assert.Equal(0L, await db.Database.SqlQuery<long>($"SELECT count(*) AS \"Value\" FROM tavern_messages WHERE conversation_id = {id}")
            .SingleAsync());
        var audit = await db.AuditEvents.Where(item => item.TargetType == "tavern-conversation" && item.TargetId == id.ToString("D"))
            .ToArrayAsync();
        Assert.Contains(audit, item => item.Action == "tavern.chat.remove-messages");
        Assert.Contains(audit, item => item.Action == "tavern.chat.delete");
        Assert.DoesNotContain("私有正文", System.Text.Json.JsonSerializer.Serialize(audit), StringComparison.Ordinal);

        async Task<TavernConversationDetail> Read() => (await owner.GetFromJsonAsync<TavernConversationDetail>(path))!;
        async Task<TavernCharacterPage> Ranked(string sort, int offset) => (await owner.GetFromJsonAsync<TavernCharacterPage>(
            $"{roleEndpoint}?search={Uri.EscapeDataString("岸边旅人")}&sort={sort}&offset={offset}&take=1"))!;

        static async Task<TavernConversation> Save(Task<HttpResponseMessage> pending)
        {
            using var response = await pending;
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return (await response.Content.ReadFromJsonAsync<TavernConversation>())!;
        }
    }
}
