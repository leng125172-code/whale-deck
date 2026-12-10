using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using WhaleDeck.Application.Services;
using WhaleDeck.Infrastructure.Persistence;

namespace WhaleDeck.IntegrationTests;

public sealed partial class NativeTavernCharacterTests
{
    private static async Task VerifyChatBranches(HttpClient owner, HttpClient secondSession, HttpClient peer, PlatformDbContext db)
    {
        const string chats = "/api/v1/ai/conversations";
        const string roles = "/api/v1/tavern/characters";
        var role = Guid.NewGuid();
        var root = Guid.NewGuid();
        var branchId = Guid.NewGuid();
        var checkpointId = Guid.NewGuid();
        var rootPath = $"{chats}/{root:D}";
        var branchPath = $"{chats}/{branchId:D}";
        var checkpointPath = $"{chats}/{checkpointId:D}";
        using (var added = await owner.PutAsJsonAsync($"{roles}/{role:D}",
            new SaveTavernCharacter(0, new("分支角色", "", "", "", "旅途开始", [], ""))))
            Assert.Equal(HttpStatusCode.Created, added.StatusCode);
        var source = await Saved(owner.PutAsJsonAsync(rootPath, new CreateTavernConversation(role, "原始聊天")));
        var first = Guid.NewGuid();
        var deleted = Guid.NewGuid();
        var cutoff = Guid.NewGuid();
        source = await Saved(owner.PostAsJsonAsync(rootPath + "/messages", new AppendTavernMessage(first, source.Version, "分歧前")));
        source = await Saved(owner.PostAsJsonAsync(rootPath + "/messages", new AppendTavernMessage(deleted, source.Version, "已删除的声音")));
        source = await Saved(owner.PostAsJsonAsync(rootPath + "/messages", new AppendTavernMessage(cutoff, source.Version, "岔路")));
        source = await Saved(owner.PostAsJsonAsync(rootPath + "/messages",
            new AppendTavernMessage(Guid.NewGuid(), source.Version, "分支之后的父聊天私有内容")));
        source = await Saved(owner.PutAsJsonAsync($"{rootPath}/messages/{first:D}", new EditTavernMessage(source.Version, "分歧前", true)));
        source = await Saved(owner.PostAsJsonAsync(rootPath + "/messages/remove", new RemoveTavernMessages(source.Version, [deleted])));

        var expectedVersion = source.Version;
        var command = new CreateTavernBranch(expectedVersion, cutoff, "向右的分支", "branch");
        var missingId = Guid.NewGuid();
        using (var stale = await owner.PutAsJsonAsync($"{rootPath}/branches/{missingId:D}", command with { ExpectedVersion = expectedVersion - 1 }))
            Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        using (var gone = await owner.PutAsJsonAsync($"{rootPath}/branches/{missingId:D}", command with { MessageId = deleted }))
            Assert.Equal(HttpStatusCode.NotFound, gone.StatusCode);
        using (var gone = await owner.GetAsync($"{chats}/{missingId:D}"))
            Assert.Equal(HttpStatusCode.NotFound, gone.StatusCode);
        using (var self = await owner.PutAsJsonAsync($"{rootPath}/branches/{root:D}", command))
            Assert.Equal(HttpStatusCode.BadRequest, self.StatusCode);

        var branch = await Saved(owner.PutAsJsonAsync($"{rootPath}/branches/{branchId:D}", command));
        var checkpoint = await Saved(owner.PutAsJsonAsync($"{rootPath}/branches/{checkpointId:D}",
            command with { Title = "记住这个路口", Kind = "checkpoint" }));
        Assert.Equal(new TavernConversationOrigin(root, cutoff, "branch"), branch.Origin);
        Assert.Equal(new TavernConversationOrigin(root, cutoff, "checkpoint"), checkpoint.Origin);
        Assert.Equal(role, checkpoint.CharacterId);
        var view = await Read(branchPath);
        var savedPoint = await Read(checkpointPath);
        Assert.True(view.ParentAvailable);
        Assert.Equal(["旅途开始", "分歧前", "岔路"], view.Messages.Select(item => item.Text));
        Assert.Equal([1L, 2L, 3L], view.Messages.Select(item => item.Position));
        Assert.True(view.Messages[1].Excluded);
        Assert.Equal("character", view.Messages[0].Speaker);
        Assert.Equal(view.Messages.Select(item => item.Text), savedPoint.Messages.Select(item => item.Text));
        Assert.DoesNotContain(view.Messages, child => savedPoint.Messages.Any(marker => marker.Id == child.Id));
        Assert.DoesNotContain(view.Messages, child => child.Id == first || child.Id == cutoff);
        Assert.Equal(expectedVersion, (await Read(rootPath)).Conversation.Version);

        var branchMessage = Guid.NewGuid();
        branch = await Saved(owner.PostAsJsonAsync(branchPath + "/messages", new AppendTavernMessage(branchMessage, branch.Version, "分支新消息")));
        Assert.Collection((await Read(branchPath)).Messages, item => Assert.Equal(1, item.Position), item => Assert.Equal(2, item.Position),
            item => Assert.Equal(3, item.Position), item => { Assert.Equal(4, item.Position); Assert.Equal(branchMessage, item.Id); });
        await Saved(owner.PutAsJsonAsync($"{branchPath}/messages/{view.Messages[1].Id:D}",
            new EditTavernMessage(branch.Version, "改写分支", false)));
        Assert.Equal("分歧前", (await Read(checkpointPath)).Messages[1].Text);
        Assert.Equal("分歧前", (await Read(rootPath)).Messages.Single(item => item.Id == first).Text);

        source = await Saved(owner.PutAsJsonAsync(rootPath + "/title", new RenameTavernConversation(source.Version, "新父聊天名称")));
        Assert.Equal("新父聊天名称", (await Read(rootPath)).Conversation.Title);
        Assert.Equal(root, (await Read(checkpointPath)).Conversation.Origin!.ParentId);
        Assert.True((await Read(checkpointPath)).ParentAvailable);
        Assert.Equal(branchId, (await Saved(secondSession.PutAsJsonAsync($"{rootPath}/branches/{branchId:D}", command))).Id);

        var raceId = Guid.NewGuid();
        var race = await Task.WhenAll(
            owner.PutAsJsonAsync($"{rootPath}/branches/{raceId:D}", new CreateTavernBranch(source.Version, cutoff, "并发的分支", "branch")),
            secondSession.PutAsJsonAsync($"{rootPath}/messages/{cutoff:D}", new EditTavernMessage(source.Version, "父聊天在并发中更新", false)));
        try
        {
            Assert.Equal(HttpStatusCode.OK, race[1].StatusCode);
            source = (await race[1].Content.ReadFromJsonAsync<TavernConversation>())!;
            if (race[0].StatusCode == HttpStatusCode.OK)
                Assert.Equal("岔路", (await Read($"{chats}/{raceId:D}")).Messages[^1].Text);
            else
            {
                Assert.Equal(HttpStatusCode.Conflict, race[0].StatusCode);
                using var notCreated = await owner.GetAsync($"{chats}/{raceId:D}");
                Assert.Equal(HttpStatusCode.NotFound, notCreated.StatusCode);
            }
        }
        finally
        {
            foreach (var response in race) response.Dispose();
        }

        var peerRole = Guid.NewGuid();
        var csrf = (await peer.GetFromJsonAsync<CsrfToken>("/test/csrf"))!;
        using (var peerCreate = PeerPut($"{roles}/{peerRole:D}",
            new SaveTavernCharacter(0, new("另一个账号的角色", "", "", "", "", [], ""))))
        using (var response = await peer.SendAsync(peerCreate))
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using (var peerBranch = PeerPut($"{rootPath}/branches/{Guid.NewGuid():D}", command))
        using (var response = await peer.SendAsync(peerBranch))
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        using (var response = await peer.GetAsync(checkpointPath))
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        var wrongOwner = await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO tavern_conversations (owner_subject, id, character_id, character_name, title, version, deleted,
                created_at_utc, updated_at_utc, last_activity_at_utc, parent_id, parent_message_id, parent_version, branch_kind, macro_origin_id)
            VALUES ('tavern-http-other', {Guid.NewGuid()}, {peerRole}, 'peer', 'peer', 1, false,
                now(), now(), now(), {root}, {cutoff}, 1, 'branch', {root})
            """));
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, wrongOwner.SqlState);
        Assert.StartsWith("FK_tavern_conversations_tavern_conversations_", wrongOwner.ConstraintName, StringComparison.Ordinal);

        using (var response = await owner.DeleteAsync($"{rootPath}?expectedVersion={source.Version}"))
            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.False((await Read(checkpointPath)).ParentAvailable);
        Assert.Equal(savedPoint.Messages, (await Read(checkpointPath)).Messages);
        Assert.Equal("分支新消息", (await Read(branchPath)).Messages[^1].Text);
        using (var response = await owner.GetAsync(rootPath))
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);

        HttpRequestMessage PeerPut(string path, object payload)
        {
            var request = new HttpRequestMessage(HttpMethod.Put, path) { Content = JsonContent.Create(payload) };
            request.Headers.Add("Origin", peer.BaseAddress!.GetLeftPart(UriPartial.Authority));
            request.Headers.Add(CsrfHeader, csrf.Token);
            return request;
        }

        async Task<TavernConversationDetail> Read(string path) => (await secondSession.GetFromJsonAsync<TavernConversationDetail>(path))!;

        static async Task<TavernConversation> Saved(Task<HttpResponseMessage> pending)
        {
            using var response = await pending;
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return (await response.Content.ReadFromJsonAsync<TavernConversation>())!;
        }
    }
}
