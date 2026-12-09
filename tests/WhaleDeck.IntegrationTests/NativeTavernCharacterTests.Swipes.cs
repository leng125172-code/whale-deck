using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using WhaleDeck.Application.Services;

namespace WhaleDeck.IntegrationTests;

public sealed partial class NativeTavernCharacterTests
{
    private static async Task VerifySwipes(HttpClient owner, HttpClient secondSession, HttpClient other)
    {
        var role = Guid.NewGuid();
        var id = Guid.NewGuid();
        var path = $"/api/v1/ai/conversations/{id:D}";
        using (var response = await owner.PutAsJsonAsync($"/api/v1/tavern/characters/{role:D}",
            new SaveTavernCharacter(0, new("候选测试角色", "", "", "", "", [], ""))))
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        const string archive = """
            {"chat_metadata":{}}
            {"is_user":true,"mes":"用户正文","swipes":["用户正文","不得切换用户"]}
            {"is_user":false,"mes":"原回复","swipes":["原回复","备用回复",""],"swipe_id":0,"extra":{"isSmallSys":true,"custom":"原附加"},"swipe_info":[{}, {"send_date":"2026-01-02T03:04:05Z","extra":{"custom":"备用附加"}},{}],"unknown":{"keep":42}}
            """;
        using (var response = await owner.PutAsync(path + $"/archive.jsonl?characterId={role:D}",
            new StringContent(archive, Encoding.UTF8, "application/x-ndjson")))
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var view = await Read();
        var message = view.Messages[1];
        Assert.Null(view.Messages[0].Swipes);
        Assert.Equal(new TavernMessageSwipes(3, 0), message.Swipes);
        var swipe = path + $"/messages/{message.Id:D}/swipe";
        using (var noOp = await owner.PutAsJsonAsync(swipe, new SelectTavernSwipe(1, 0)))
            Assert.Equal(1, (await noOp.Content.ReadFromJsonAsync<TavernConversation>())!.Version);
        var selected = await Select(1, 1);
        Assert.Equal(2, selected.Version);
        view = await Read();
        Assert.Equal("备用回复", view.Messages[1].Text);
        Assert.True(view.Messages[1].Excluded);
        Assert.Equal(new TavernMessageSwipes(3, 1), view.Messages[1].Swipes);
        var exported = await Export(selected.Version);
        Assert.Equal(1, exported["swipe_id"]!.GetValue<int>());
        Assert.Equal("备用附加", exported["extra"]!["custom"]!.GetValue<string>());
        Assert.True(exported["extra"]!["isSmallSys"]!.GetValue<bool>());
        Assert.Equal(42, exported["unknown"]!["keep"]!.GetValue<int>());
        using (var response = await owner.PutAsJsonAsync(swipe, new SelectTavernSwipe(1, 0)))
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        foreach (var invalid in new[] { -1, 3, 1000 })
        {
            using var response = await owner.PutAsJsonAsync(swipe, new SelectTavernSwipe(2, invalid));
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }
        using (var response = await owner.PutAsJsonAsync(path + $"/messages/{view.Messages[0].Id:D}/swipe", new SelectTavernSwipe(2, 1)))
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using (var response = await secondSession.PutAsJsonAsync(path + $"/messages/{message.Id:D}", new EditTavernMessage(2, "编辑备用", false)))
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        exported = await Export(3);
        Assert.Equal("编辑备用", exported["swipes"]![1]!.GetValue<string>());
        Assert.Equal("原回复", exported["swipes"]![0]!.GetValue<string>());
        await Select(3, 0);
        Assert.Equal("原回复", (await Read()).Messages[1].Text);
        await Select(4, 2);
        Assert.Equal("", (await Read()).Messages[1].Text);
        using (var response = await owner.PutAsJsonAsync(path + $"/messages/{message.Id:D}", new EditTavernMessage(5, "", true)))
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var copyId = Guid.NewGuid();
        using (var response = await owner.PostAsJsonAsync(path + $"/messages/{message.Id:D}/copies", new CopyTavernMessage(copyId, 6)))
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using (var response = await owner.PutAsJsonAsync(path + $"/messages/{copyId:D}/swipe", new SelectTavernSwipe(7, 1)))
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        view = await Read();
        Assert.Equal("", view.Messages[1].Text);
        Assert.Equal("编辑备用", view.Messages[2].Text);
        var branchId = Guid.NewGuid();
        using (var response = await owner.PutAsJsonAsync(path + $"/branches/{branchId:D}", new CreateTavernBranch(8, copyId, "候选独立分支", "branch")))
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var branch = (await owner.GetFromJsonAsync<TavernConversationDetail>($"/api/v1/ai/conversations/{branchId:D}"))!;
        Assert.Equal(new TavernMessageSwipes(3, 1), branch.Messages[2].Swipes);
        var race = await Task.WhenAll(owner.PutAsJsonAsync(swipe, new SelectTavernSwipe(8, 0)),
            secondSession.PutAsJsonAsync(swipe, new SelectTavernSwipe(8, 1)));
        try
        {
            var winner = Assert.Single(race, response => response.StatusCode == HttpStatusCode.OK);
            Assert.Single(race, response => response.StatusCode == HttpStatusCode.Conflict);
            var expectedIndex = winner == race[0] ? 0 : 1;
            var committed = await Read();
            Assert.Equal(9, committed.Conversation.Version);
            Assert.Equal(expectedIndex, committed.Messages[1].Swipes!.Selected);
            Assert.Equal(expectedIndex == 0 ? "原回复" : "编辑备用", committed.Messages[1].Text);
            Assert.Equal(expectedIndex, (await Export(9))["swipe_id"]!.GetValue<int>());
        }
        finally { foreach (var response in race) response.Dispose(); }
        var unchanged = (await owner.GetFromJsonAsync<TavernConversationDetail>($"/api/v1/ai/conversations/{branchId:D}"))!;
        Assert.Equal(branch.Conversation, unchanged.Conversation);
        Assert.Equal(branch.Messages, unchanged.Messages);
        var csrf = (await other.GetFromJsonAsync<CsrfToken>("/test/csrf"))!;
        using (var request = new HttpRequestMessage(HttpMethod.Put, swipe) { Content = JsonContent.Create(new SelectTavernSwipe(9, 0)) })
        {
            request.Headers.Add("Origin", other.BaseAddress!.GetLeftPart(UriPartial.Authority));
            request.Headers.Add(CsrfHeader, csrf.Token);
            using var response = await other.SendAsync(request);
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }

        await VerifyGreetingCandidates(owner);

        async Task<TavernConversationDetail> Read() => (await secondSession.GetFromJsonAsync<TavernConversationDetail>(path))!;
        async Task<TavernConversation> Select(long version, int index)
        {
            using var response = await owner.PutAsJsonAsync(swipe, new SelectTavernSwipe(version, index));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return (await response.Content.ReadFromJsonAsync<TavernConversation>())!;
        }
        async Task<JsonNode> Export(long version)
        {
            using var response = await owner.GetAsync(path + $"/archive.jsonl?expectedVersion={version}");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return JsonNode.Parse((await response.Content.ReadAsStringAsync()).Split('\n')[2])!;
        }
    }

    private static async Task VerifyGreetingCandidates(HttpClient owner)
    {
        var role = Guid.NewGuid();
        var id = Guid.NewGuid();
        var path = $"/api/v1/ai/conversations/{id:D}";
        using (var response = await owner.PutAsJsonAsync($"/api/v1/tavern/characters/{role:D}",
            new SaveTavernCharacter(0, new("备选开场白角色", "", "", "", "主开场白", ["第一备选", "第二备选"], ""))))
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using (var response = await owner.PutAsJsonAsync(path, new CreateTavernConversation(role, "使用备选开场白")))
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var view = (await owner.GetFromJsonAsync<TavernConversationDetail>(path))!;
        var message = Assert.Single(view.Messages);
        Assert.Equal("主开场白", message.Text);
        Assert.Equal(new TavernMessageSwipes(3, 0), message.Swipes);
        using (var response = await owner.PutAsJsonAsync($"/api/v1/tavern/characters/{role:D}",
            new SaveTavernCharacter(1, new("备选开场白角色", "", "", "", "之后改卡", ["之后改备选"], ""))))
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using (var response = await owner.PutAsJsonAsync(path + $"/messages/{message.Id:D}/swipe", new SelectTavernSwipe(1, 2)))
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var changed = (await owner.GetFromJsonAsync<TavernConversationDetail>(path))!;
        Assert.Equal("第二备选", Assert.Single(changed.Messages).Text);
        var later = $"/api/v1/ai/conversations/{Guid.NewGuid():D}";
        using (var response = await owner.PutAsJsonAsync(later, new CreateTavernConversation(role, "使用之后的角色卡")))
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var fresh = (await owner.GetFromJsonAsync<TavernConversationDetail>(later))!;
        Assert.Equal("之后改卡", Assert.Single(fresh.Messages).Text);
        Assert.Equal(new TavernMessageSwipes(2, 0), fresh.Messages[0].Swipes);
        using (var response = await owner.PutAsJsonAsync($"/api/v1/tavern/characters/{role:D}",
            new SaveTavernCharacter(2, new("备选开场白角色", "", "", "", "", ["没有主开场白的备选"], ""))))
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var emptyPath = $"/api/v1/ai/conversations/{Guid.NewGuid():D}";
        using (var response = await owner.PutAsJsonAsync(emptyPath, new CreateTavernConversation(role, "空主开场白")))
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var empty = (await owner.GetFromJsonAsync<TavernConversationDetail>(emptyPath))!;
        Assert.Equal("", Assert.Single(empty.Messages).Text);
        using (var response = await owner.PutAsJsonAsync(emptyPath + $"/messages/{empty.Messages[0].Id:D}/swipe", new SelectTavernSwipe(1, 1)))
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("没有主开场白的备选", Assert.Single((await owner.GetFromJsonAsync<TavernConversationDetail>(emptyPath))!.Messages).Text);
    }
}
