using System.Net;
using System.Net.Http.Json;
using WhaleDeck.Application.Services;

namespace WhaleDeck.IntegrationTests;

public sealed partial class NativeTavernCharacterTests
{
    private static async Task VerifyAuthorNotes(HttpClient owner, HttpClient second, HttpClient other,
        HttpClient anonymous, HttpClient denied, Directory directory)
    {
        const string defaults = "/api/v1/tavern/author-note-defaults";
        using (var response = await anonymous.GetAsync(defaults)) Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        using (var response = await denied.GetAsync(defaults)) Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        var initial = (await owner.GetFromJsonAsync<TavernAuthorNoteSettings>(defaults))!;
        Assert.Equal(0, initial.Version);
        var draft = new TavernAuthorNoteDraft("PRIVATE_HTTP_NOTE {{char}}", 3, 2, 7, 1);
        var command = new SaveTavernAuthorNoteSettings(0, draft, true);
        using (var request = new HttpRequestMessage(HttpMethod.Put, defaults) { Content = JsonContent.Create(command) })
        {
            request.Headers.Add("Origin", "http://other.example");
            using var response = await owner.SendAsync(request);
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }
        var csrf = owner.DefaultRequestHeaders.GetValues(CsrfHeader).Single();
        owner.DefaultRequestHeaders.Remove(CsrfHeader);
        try
        {
            using var response = await owner.PutAsJsonAsync(defaults, command);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }
        finally { owner.DefaultRequestHeaders.Add(CsrfHeader, csrf); }
        using (var response = await owner.PutAsJsonAsync(defaults, command with { Draft = draft with { Interval = -1 } }))
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using (var response = await owner.PutAsJsonAsync(defaults, command))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Contains("no-store", response.Headers.CacheControl!.ToString(), StringComparison.Ordinal);
        }
        Assert.Equal(draft, (await second.GetFromJsonAsync<TavernAuthorNoteSettings>(defaults))!.Draft);
        Assert.Equal(0, (await other.GetFromJsonAsync<TavernAuthorNoteSettings>(defaults))!.Version);
        using (var response = await second.PutAsJsonAsync(defaults, command)) Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var role = Guid.NewGuid(); var chat = Guid.NewGuid(); var path = $"/api/v1/ai/conversations/{chat:D}";
        using (var response = await owner.PutAsJsonAsync($"/api/v1/tavern/characters/{role:D}",
            new SaveTavernCharacter(0, new("author note", "", "", "", "", [], ""))))
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using (var response = await owner.PutAsJsonAsync(path, new CreateTavernConversation(role, "private author note")))
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var endpoint = path + "/author-note";
        using (var response = await anonymous.GetAsync(endpoint + "?expectedVersion=1")) Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        using (var response = await other.GetAsync(endpoint + "?expectedVersion=1")) Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        using (var response = await denied.GetAsync(endpoint + "?expectedVersion=1")) Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(draft, (await second.GetFromJsonAsync<TavernChatAuthorNote>(endpoint + "?expectedVersion=1"))!.Draft);
        using (var response = await owner.GetAsync(endpoint + "?expectedVersion=2")) Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var otherCsrf = (await other.GetFromJsonAsync<CsrfToken>("/test/csrf"))!;
        using (var request = new HttpRequestMessage(HttpMethod.Put, endpoint)
        { Content = JsonContent.Create(new SaveTavernChatAuthorNote(1, new())) })
        {
            request.Headers.Add("Origin", other.BaseAddress!.GetLeftPart(UriPartial.Authority));
            request.Headers.Add(CsrfHeader, otherCsrf.Token);
            using var response = await other.SendAsync(request);
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }
        using (var response = await second.PutAsJsonAsync(endpoint, new SaveTavernChatAuthorNote(1, new("chat only", 0, 1, 0, 2))))
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using (var response = await owner.PutAsJsonAsync(endpoint, new SaveTavernChatAuthorNote(1, draft)))
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var writes = await Task.WhenAll(owner.PutAsJsonAsync(endpoint, new SaveTavernChatAuthorNote(2, new("first"))),
            second.PutAsJsonAsync(endpoint, new SaveTavernChatAuthorNote(2, new("second"))));
        try
        {
            Assert.Single(writes, response => response.StatusCode == HttpStatusCode.OK);
            Assert.Single(writes, response => response.StatusCode == HttpStatusCode.Conflict);
        }
        finally { foreach (var response in writes) response.Dispose(); }
        Assert.Equal(3, (await second.GetFromJsonAsync<TavernChatAuthorNote>(endpoint + "?expectedVersion=3"))!.ConversationVersion);
        using (var response = await second.PutAsJsonAsync(endpoint,
            new SaveTavernChatAuthorNote(3, new("NOTE {{char}} {{datetimeformat x}}", 1, 1, 0, 2))))
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var inspected = (await owner.GetFromJsonAsync<TavernContextInspection>(path + "/context?expectedVersion=4&timeZoneId=UTC&locale=en"))!;
        Assert.Equal(0, inspected.AuthorNote!.UserMessages); Assert.Equal(1, inspected.AuthorNote.SettingsVersion);
        Assert.Equal(0, inspected.AuthorNote.MessagesUntilInsertion); Assert.False(inspected.AuthorNote.CounterDisabled);
        var insertion = Assert.Single(inspected.Items, item => item.Kind == "author-note");
        Assert.Equal("assistant", insertion.Role); Assert.Equal("author note", insertion.Name);
        Assert.Equal("NOTE author note " + inspected.MacroTime!.Now.ToUnixTimeMilliseconds(), insertion.Content);
        var scanPath = path + "/worldbook-scan?expectedVersion=4&timeZoneId=UTC&locale=en";
        var scanned = (await owner.GetFromJsonAsync<TavernWorldKeywordScanResult>(scanPath))!;
        foreach (var (client, code) in new[] { (anonymous, HttpStatusCode.Unauthorized), (other, HttpStatusCode.NotFound), (denied, HttpStatusCode.Forbidden) })
            using (var response = await client.GetAsync(path + "/context?expectedVersion=4")) Assert.Equal(code, response.StatusCode);
        directory.RevokedSubject = "tavern-http-owner";
        try
        {
            using (var response = await owner.GetAsync(defaults)) Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            using (var response = await second.GetAsync(endpoint + "?expectedVersion=4")) Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            using (var response = await second.GetAsync(path + "/context?expectedVersion=4")) Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            using (var response = await second.PutAsJsonAsync(endpoint, new SaveTavernChatAuthorNote(4, draft)))
                Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }
        finally { directory.RevokedSubject = null; }
        using (var response = await owner.PutAsJsonAsync(defaults, new SaveTavernAuthorNoteSettings(1, new())))
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using (var response = await second.GetAsync(scanPath + "&snapshot=" + scanned.SnapshotHash))
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }
}
