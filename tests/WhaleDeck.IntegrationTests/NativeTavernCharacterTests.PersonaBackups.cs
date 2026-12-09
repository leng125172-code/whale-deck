using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using WhaleDeck.Application.Services;

namespace WhaleDeck.IntegrationTests;

public sealed partial class NativeTavernCharacterTests
{
    private static async Task VerifyPersonaBackups(HttpClient owner, HttpClient other, HttpClient anonymous, HttpClient denied)
    {
        const string endpoint = "/api/v1/tavern/personas";
        var state = (await owner.GetFromJsonAsync<TavernPersonaSettings>(endpoint))!;
        var role = Guid.NewGuid();
        using (var response = await owner.PutAsJsonAsync($"/api/v1/tavern/characters/{role:D}",
            new SaveTavernCharacter(0, new("备份连接角色", "", "", "", "", [], "")))) Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var first = new TavernPersona(Guid.NewGuid(), "备份旅人", "私有管理标题", "私有备份描述", "history", 7, "assistant");
        var second = first with { Id = Guid.NewGuid(), Name = "将被移除的身份" };
        using (var response = await owner.PutAsJsonAsync(endpoint, new SaveTavernPersonas(state.Version,
            new([first, second], first.Id, second.Id, [new(role, first.Id)], true, false))))
        { Assert.Equal(HttpStatusCode.OK, response.StatusCode); state = (await response.Content.ReadFromJsonAsync<TavernPersonaSettings>())!; }
        var avatarPath = endpoint + $"/{first.Id:D}/avatar.png";
        using (var png = PngContent(AnimatedCardFixture()))
        using (var response = await owner.PutAsync(avatarPath + "?expectedVersion=" + state.Version, png))
        { Assert.Equal(HttpStatusCode.OK, response.StatusCode); state = (await response.Content.ReadFromJsonAsync<TavernPersonaSettings>())!; }
        var avatar = await owner.GetByteArrayAsync(avatarPath);
        TavernConversation chat;
        using (var response = await owner.PutAsJsonAsync("/api/v1/ai/conversations/" + Guid.NewGuid().ToString("D"), new CreateTavernConversation(role, "备份聊天")))
        { Assert.Equal(HttpStatusCode.OK, response.StatusCode); chat = (await response.Content.ReadFromJsonAsync<TavernConversation>())!; }
        using (var response = await owner.PutAsJsonAsync(endpoint + $"/conversations/{chat.Id:D}/binding", new BindTavernChatPersona(state.Version, chat.Version, first.Id)))
        { Assert.Equal(HttpStatusCode.OK, response.StatusCode); chat = (await response.Content.ReadFromJsonAsync<TavernPersonaEntry>())!.Conversation; }
        using (var response = await owner.PostAsJsonAsync($"/api/v1/ai/conversations/{chat.Id:D}/messages",
            new AppendTavernMessage(Guid.NewGuid(), chat.Version, "恢复前的历史身份", new(first.Id, state.Version))))
        { Assert.Equal(HttpStatusCode.OK, response.StatusCode); chat = (await response.Content.ReadFromJsonAsync<TavernConversation>())!; }
        foreach (var (client, status) in new[] { (anonymous, HttpStatusCode.Unauthorized), (denied, HttpStatusCode.Forbidden) })
            using (var response = await client.GetAsync(endpoint + "/backup")) Assert.Equal(status, response.StatusCode);
        JsonElement backup;
        using (var response = await owner.GetAsync(endpoint + "/backup"))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode); Assert.True(response.Headers.CacheControl!.NoStore);
            Assert.Equal("application/json", response.Content.Headers.ContentType!.MediaType);
            Assert.Contains("whaledeck-personas.json", response.Content.Headers.ContentDisposition!.ToString(), StringComparison.Ordinal);
            var json = await response.Content.ReadAsStringAsync();
            backup = JsonDocument.Parse(json).RootElement.Clone();
            Assert.DoesNotContain("avatar", json, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(chat.Id.ToString("D"), json, StringComparison.Ordinal);
            Assert.Equal(JsonSerializer.Serialize(state.Draft), JsonSerializer.Serialize(TavernPersonas.ParseBackup(backup)));
        }
        var peerBackup = await other.GetFromJsonAsync<JsonElement>(endpoint + "/backup");
        Assert.DoesNotContain(first.Id.ToString("D"), peerBackup.GetRawText(), StringComparison.Ordinal);
        using (var response = await owner.PostAsJsonAsync(endpoint + "/restore", new RestoreTavernPersonas(state.Version - 1, backup, state.WorldBookBindings)))
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        using (var request = new HttpRequestMessage(HttpMethod.Post, endpoint + "/restore")
        { Content = JsonContent.Create(new RestoreTavernPersonas(state.Version, backup, state.WorldBookBindings)) })
        {
            request.Headers.Add("Origin", "http://outside.example");
            using var response = await owner.SendAsync(request); Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }
        var csrf = (await denied.GetFromJsonAsync<CsrfToken>("/test/csrf"))!;
        using (var request = new HttpRequestMessage(HttpMethod.Post, endpoint + "/restore")
        { Content = JsonContent.Create(new RestoreTavernPersonas(0, backup)) })
        {
            request.Headers.Add("Origin", denied.BaseAddress!.GetLeftPart(UriPartial.Authority)); request.Headers.Add(CsrfHeader, csrf.Token);
            using var response = await denied.SendAsync(request); Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }
        using (var response = await owner.PostAsJsonAsync(endpoint + "/restore", new RestoreTavernPersonas(state.Version, backup, state.WorldBookBindings)))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var restored = (await response.Content.ReadFromJsonAsync<TavernPersonaRestoreResult>())!;
            Assert.Equal(0, restored.SkippedCharacterConnections); Assert.Equal(state.Version + 1, restored.Settings.Version);
            Assert.Equal(JsonSerializer.Serialize(state.Draft), JsonSerializer.Serialize(restored.Settings.Draft)); state = restored.Settings;
        }
        Assert.Equal(avatar, await owner.GetByteArrayAsync(avatarPath));
        var reloadedChat = (await owner.GetFromJsonAsync<TavernConversationDetail>($"/api/v1/ai/conversations/{chat.Id:D}"))!.Conversation;
        Assert.Equal(chat.PersonaId, reloadedChat.PersonaId); Assert.Equal(chat.Version, reloadedChat.Version);
        // A different owner can restore configuration content, but receives no foreign role, picture or chat authority.
        var peer = (await other.GetFromJsonAsync<TavernPersonaSettings>(endpoint))!;
        using (var response = await other.PostAsJsonAsync(endpoint + "/restore", new RestoreTavernPersonas(peer.Version, backup, peer.WorldBookBindings)))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var restored = (await response.Content.ReadFromJsonAsync<TavernPersonaRestoreResult>())!;
            Assert.Equal(1, restored.SkippedCharacterConnections); Assert.Empty(restored.Settings.Draft.CharacterConnections!); Assert.Empty(restored.Settings.AvatarIds!);
        }
        using (var response = await other.GetAsync(avatarPath)) Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        using (var response = await other.GetAsync($"/api/v1/ai/conversations/{chat.Id:D}")) Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        // Invalid content must not partially replace configuration or prune an existing picture/binding.
        using (var invalid = JsonDocument.Parse(backup.GetRawText().Replace("\"schemaVersion\":2", "\"schemaVersion\":99", StringComparison.Ordinal)))
        using (var response = await owner.PostAsJsonAsync(endpoint + "/restore", new RestoreTavernPersonas(state.Version, invalid.RootElement)))
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(state.Version, (await owner.GetFromJsonAsync<TavernPersonaSettings>(endpoint))!.Version);
        Assert.Equal(avatar, await owner.GetByteArrayAsync(avatarPath));
        var changed = state.Draft with { Personas = [first with { Name = "恢复后的旅人" }], DefaultId = first.Id };
        var replacement = JsonSerializer.SerializeToElement(new TavernPersonaBackup("whaledeck.personas", 1, changed), JsonSerializerOptions.Web);
        var attempts = await Task.WhenAll(owner.PostAsJsonAsync(endpoint + "/restore", new RestoreTavernPersonas(state.Version, replacement)),
            owner.PostAsJsonAsync(endpoint + "/restore", new RestoreTavernPersonas(state.Version, replacement)));
        try { Assert.Single(attempts, response => response.StatusCode == HttpStatusCode.OK); Assert.Single(attempts, response => response.StatusCode == HttpStatusCode.Conflict); }
        finally { foreach (var response in attempts) response.Dispose(); }
        Assert.Equal(avatar, await owner.GetByteArrayAsync(avatarPath));
        state = (await owner.GetFromJsonAsync<TavernPersonaSettings>(endpoint))!;
        var empty = JsonSerializer.SerializeToElement(new TavernPersonaBackup("whaledeck.personas", 1, TavernPersonas.Empty.Draft), JsonSerializerOptions.Web);
        using (var response = await owner.PostAsJsonAsync(endpoint + "/restore", new RestoreTavernPersonas(state.Version, empty))) Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using (var response = await owner.GetAsync(avatarPath)) Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        reloadedChat = (await owner.GetFromJsonAsync<TavernConversationDetail>($"/api/v1/ai/conversations/{chat.Id:D}"))!.Conversation;
        Assert.Null(reloadedChat.PersonaId); Assert.Equal(chat.Version + 1, reloadedChat.Version);
        var historical = (await owner.GetFromJsonAsync<TavernConversationDetail>($"/api/v1/ai/conversations/{chat.Id:D}"))!;
        Assert.Equal(first.Name, Assert.Single(historical.Messages).Identity!.Name);
        using (var response = await owner.DeleteAsync($"/api/v1/tavern/characters/{role:D}?expectedVersion=1")) Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        state = (await owner.GetFromJsonAsync<TavernPersonaSettings>(endpoint))!;
        using (var response = await owner.PostAsJsonAsync(endpoint + "/restore", new RestoreTavernPersonas(state.Version, backup, state.WorldBookBindings)))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var restored = (await response.Content.ReadFromJsonAsync<TavernPersonaRestoreResult>())!;
            Assert.Equal(1, restored.SkippedCharacterConnections); Assert.Empty(restored.Settings.Draft.CharacterConnections!); Assert.Empty(restored.Settings.AvatarIds!);
        }
        reloadedChat = (await owner.GetFromJsonAsync<TavernConversationDetail>($"/api/v1/ai/conversations/{chat.Id:D}"))!.Conversation;
        Assert.Null(reloadedChat.PersonaId); // The backup never revives removed chat bindings or images.
    }
}
