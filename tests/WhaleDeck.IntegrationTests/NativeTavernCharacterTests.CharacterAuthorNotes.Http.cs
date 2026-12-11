using System.Net;
using System.Net.Http.Json;
using WhaleDeck.Application.Services;

namespace WhaleDeck.IntegrationTests;

public sealed partial class NativeTavernCharacterTests
{
    private static async Task VerifyCharacterAuthorNotes(HttpClient owner, HttpClient second, HttpClient other,
        HttpClient anonymous, HttpClient denied, Directory directory)
    {
        var role = Guid.NewGuid(); var root = $"/api/v1/tavern/characters/{role:D}"; var path = root + "/author-note";
        var draft = new TavernCharacterDraft("character note", "", "", "", "", [], "");
        using (var response = await owner.PutAsJsonAsync(root, new SaveTavernCharacter(0, draft))) Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        foreach (var (client, code) in new[] { (anonymous, HttpStatusCode.Unauthorized), (other, HttpStatusCode.NotFound), (denied, HttpStatusCode.Forbidden) })
            using (var response = await client.GetAsync(path)) Assert.Equal(code, response.StatusCode);
        var original = (await second.GetFromJsonAsync<TavernCharacterAuthorNoteSettings>(path))!;
        Assert.Equal(new(role, 1, 0, new("")), original);
        var command = new SaveTavernCharacterAuthorNote(0, 1, new("PRIVATE_ROLE_NOTE {{char}}", true));
        using (var request = new HttpRequestMessage(HttpMethod.Put, path) { Content = JsonContent.Create(command) })
        {
            request.Headers.Add("Origin", "http://other.example");
            using var response = await owner.SendAsync(request); Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }
        var csrf = owner.DefaultRequestHeaders.GetValues(CsrfHeader).Single(); owner.DefaultRequestHeaders.Remove(CsrfHeader);
        try { using var response = await owner.PutAsJsonAsync(path, command); Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode); }
        finally { owner.DefaultRequestHeaders.Add(CsrfHeader, csrf); }
        using (var response = await owner.PutAsJsonAsync(path, command with { Draft = command.Draft! with { Position = 3 } })) Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var otherCsrf = (await other.GetFromJsonAsync<CsrfToken>("/test/csrf"))!;
        using (var request = new HttpRequestMessage(HttpMethod.Put, path) { Content = JsonContent.Create(command) })
        {
            request.Headers.Add("Origin", other.BaseAddress!.GetLeftPart(UriPartial.Authority)); request.Headers.Add(CsrfHeader, otherCsrf.Token);
            using var response = await other.SendAsync(request); Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }
        using (var response = await owner.PutAsJsonAsync(path, command))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode); Assert.Contains("no-store", response.Headers.CacheControl!.ToString(), StringComparison.Ordinal);
        }
        using (var response = await second.PutAsJsonAsync(path, command)) Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var races = await Task.WhenAll(owner.PutAsJsonAsync(path, new SaveTavernCharacterAuthorNote(1, 1, new("first", true, 1))),
            second.PutAsJsonAsync(path, new SaveTavernCharacterAuthorNote(1, 1, new("second", true, 2))));
        try { Assert.Single(races, response => response.StatusCode == HttpStatusCode.OK); Assert.Single(races, response => response.StatusCode == HttpStatusCode.Conflict); }
        finally { foreach (var response in races) response.Dispose(); }
        using (var response = await owner.PutAsJsonAsync(path, new SaveTavernCharacterAuthorNote(2, 1, new("ROLE_ONLY", true)))) Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var chat = Guid.NewGuid(); var chatPath = $"/api/v1/ai/conversations/{chat:D}";
        using (var response = await owner.PutAsJsonAsync(chatPath, new CreateTavernConversation(role, "role note source"))) Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var scanPath = chatPath + "/worldbook-scan?expectedVersion=1";
        var first = (await owner.GetFromJsonAsync<TavernWorldKeywordScanResult>(scanPath))!;
        // A version-only character note change must invalidate the old snapshot too.
        using (var response = await owner.PutAsJsonAsync(path, new SaveTavernCharacterAuthorNote(3, 1, new("ROLE_ONLY", true)))) Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using (var response = await second.GetAsync(scanPath + "&snapshot=" + first.SnapshotHash)) Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var inspected = (await second.GetFromJsonAsync<TavernContextInspection>(chatPath + "/context?expectedVersion=1"))!;
        Assert.Equal(1, inspected.CharacterVersion); Assert.Equal(1, inspected.ConversationVersion);
        Assert.Equal(4, inspected.AuthorNote!.CharacterSettingsVersion); Assert.True(inspected.AuthorNote.CharacterEnabled);
        Assert.Equal("ROLE_ONLY", Assert.Single(inspected.Items, item => item.Kind == "author-note").Content);
        using (var response = await owner.PutAsJsonAsync(root, new SaveTavernCharacter(1, draft with { Name = "renamed note role" }))) Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using (var response = await second.PutAsJsonAsync(path, new SaveTavernCharacterAuthorNote(4, 1, new("stale role", true)))) Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var latest = (await second.GetFromJsonAsync<TavernCharacterAuthorNoteSettings>(path))!;
        Assert.Equal(2, latest.CharacterVersion); Assert.Equal(4, latest.Version); Assert.Equal("ROLE_ONLY", latest.Draft.Content);
        using (var response = await second.PutAsJsonAsync(path, new SaveTavernCharacterAuthorNote(4, 2, new("KEPT_WHILE_DISABLED", false)))) Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.DoesNotContain((await second.GetFromJsonAsync<TavernContextInspection>(chatPath + "/context?expectedVersion=1"))!.Items, item => item.Kind == "author-note");
        directory.RevokedSubject = "tavern-http-owner";
        try
        {
            using (var response = await owner.GetAsync(path)) Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            using (var response = await second.PutAsJsonAsync(path, new SaveTavernCharacterAuthorNote(5, 2, new("revoked", true)))) Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }
        finally { directory.RevokedSubject = null; }
        using (var response = await owner.DeleteAsync(root + "?expectedVersion=2")) Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        using (var response = await second.GetAsync(path)) Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        using (var response = await second.PutAsJsonAsync(path, new SaveTavernCharacterAuthorNote(5, 2, new("cannot restore", true)))) Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }
}
