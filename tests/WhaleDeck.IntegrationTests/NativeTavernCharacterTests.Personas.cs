using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using WhaleDeck.Application.Services;

namespace WhaleDeck.IntegrationTests;

public sealed partial class NativeTavernCharacterTests
{
    private static async Task VerifyPersonas(HttpClient owner, HttpClient second, HttpClient other,
        HttpClient anonymous, HttpClient denied)
    {
        const string endpoint = "/api/v1/tavern/personas";
        using (var response = await anonymous.GetAsync(endpoint)) Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        using (var response = await denied.GetAsync(endpoint)) Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(0, (await owner.GetFromJsonAsync<TavernPersonaSettings>(endpoint))!.Version);
        var peerCsrf = (await other.GetFromJsonAsync<CsrfToken>("/test/csrf"))!;
        other.DefaultRequestHeaders.Remove("Origin");
        other.DefaultRequestHeaders.Remove(CsrfHeader);
        other.DefaultRequestHeaders.Add("Origin", other.BaseAddress!.GetLeftPart(UriPartial.Authority));
        other.DefaultRequestHeaders.Add(CsrfHeader, peerCsrf.Token);
        var first = new TavernPersona(Guid.NewGuid(), "旅人", "PRIVATE_MANAGEMENT_TITLE", "First description", "prompt", 2, "system");
        var last = new TavernPersona(Guid.NewGuid(), "记录者", "", "Second description", "history", 1, "assistant");
        var draft = new TavernPersonaDraft([first, last], first.Id, last.Id);
        using (var request = new HttpRequestMessage(HttpMethod.Put, endpoint) { Content = JsonContent.Create(new SaveTavernPersonas(0, draft)) })
        {
            request.Headers.Add("Origin", "http://other.example");
            using var response = await owner.SendAsync(request);
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }
        var csrf = owner.DefaultRequestHeaders.GetValues(CsrfHeader).Single();
        owner.DefaultRequestHeaders.Remove(CsrfHeader);
        try
        {
            using var response = await owner.PutAsJsonAsync(endpoint, new SaveTavernPersonas(0, draft));
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }
        finally { owner.DefaultRequestHeaders.Add(CsrfHeader, csrf); }
        var competing = await Task.WhenAll(owner.PutAsJsonAsync(endpoint, new SaveTavernPersonas(0, draft)),
            second.PutAsJsonAsync(endpoint, new SaveTavernPersonas(0, draft with { ActiveId = last.Id })));
        try
        {
            Assert.Single(competing, response => response.StatusCode == HttpStatusCode.OK);
            Assert.Single(competing, response => response.StatusCode == HttpStatusCode.Conflict);
        }
        finally { foreach (var response in competing) response.Dispose(); }
        using (var response = await owner.PutAsJsonAsync(endpoint, new SaveTavernPersonas(1, draft)))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Contains("no-store", response.Headers.CacheControl!.ToString(), StringComparison.Ordinal);
        }
        var saved = (await second.GetFromJsonAsync<TavernPersonaSettings>(endpoint))!;
        Assert.Equal(2, saved.Version);
        Assert.Equal(JsonSerializer.Serialize(TavernPersonaBindings.Normalize(draft)), JsonSerializer.Serialize(saved.Draft));
        Assert.Empty((await other.GetFromJsonAsync<TavernPersonaSettings>(endpoint))!.Draft.Personas!);
        foreach (var invalid in new[]
        {
            draft with { Personas = null }, draft with { Personas = [first, first] },
            draft with { ActiveId = Guid.NewGuid() }, draft with { DefaultId = Guid.Empty },
            draft with { Personas = [first with { Name = "" }, last] },
            draft with { Personas = [first with { Name = " space " }, last] },
            draft with { Personas = [first with { Title = "secret\0" }, last] },
            draft with { Personas = [first with { Description = new string('x', 16001) }, last] },
            draft with { Personas = [first with { Position = "unknown" }, last] },
            draft with { Personas = [first with { Role = "tool" }, last] },
            draft with { Personas = [first with { Depth = -1 }, last] },
            draft with { Personas = Enumerable.Range(0, 65).Select(_ => first with { Id = Guid.NewGuid() }).ToArray(), ActiveId = null, DefaultId = null },
            draft with { Personas = Enumerable.Range(0, 32).Select(_ => first with { Id = Guid.NewGuid(), Description = new string('x', 10000) }).ToArray(), ActiveId = null, DefaultId = null }
        })
        {
            using var response = await owner.PutAsJsonAsync(endpoint, new SaveTavernPersonas(2, invalid));
            Assert.Contains(response.StatusCode, new[] { HttpStatusCode.BadRequest, HttpStatusCode.RequestEntityTooLarge });
        }
        Assert.Equal(2, (await second.GetFromJsonAsync<TavernPersonaSettings>(endpoint))!.Version);
        var role = Guid.NewGuid();
        using (var response = await owner.PutAsJsonAsync($"/api/v1/tavern/characters/{role:D}",
            new SaveTavernCharacter(0, new("Persona test", "", "", "", "Opening", [], ""))))
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var chat = Guid.NewGuid();
        var path = $"/api/v1/ai/conversations/{chat:D}";
        using (var response = await owner.PutAsJsonAsync(path, new CreateTavernConversation(role, "Persona transcript")))
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var message = Guid.NewGuid();
        var original = new AppendTavernMessage(message, 1, "First speaker", new(first.Id, 2));
        using (var response = await owner.PostAsJsonAsync(path + "/messages", original)) Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var initial = (await second.GetFromJsonAsync<TavernContextInspection>(path + $"/context?expectedVersion=2&personaSettingsVersion=2&personaId={first.Id:D}"))!;
        Assert.Equal(first.Id, initial.PersonaId);
        Assert.Equal(2, initial.PersonaSettingsVersion);
        Assert.Equal("First description", Assert.Single(initial.Items, item => item.Kind == "persona.description").Content);
        Assert.DoesNotContain(initial.Items, item => item.Content.Contains("PRIVATE_MANAGEMENT_TITLE", StringComparison.Ordinal));
        draft = draft with { ActiveId = last.Id, Personas = [first with { Name = "Renamed" }, last] };
        using (var response = await owner.PutAsJsonAsync(endpoint, new SaveTavernPersonas(2, draft))) Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        // A lost receipt is replayed without changing the original identity, even after persona edits.
        using (var response = await owner.PostAsJsonAsync(path + "/messages", original)) Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using (var response = await owner.PostAsJsonAsync(path + "/messages", original with { Persona = new(last.Id, 3) }))
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        using (var response = await owner.PostAsJsonAsync(path + "/messages", new AppendTavernMessage(Guid.NewGuid(), 2, "Stale", new(first.Id, 2))))
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        using (var response = await other.PostAsJsonAsync(path + "/messages", new AppendTavernMessage(Guid.NewGuid(), 2, "foreign", new(first.Id, 2))))
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        using (var response = await other.PostAsJsonAsync(path + "/messages", original)) Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        var secondMessage = Guid.NewGuid();
        using (var response = await owner.PostAsJsonAsync(path + "/messages", new AppendTavernMessage(secondMessage, 2, "Second speaker", new(last.Id, 3))))
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var detail = (await second.GetFromJsonAsync<TavernConversationDetail>(path))!;
        Assert.Equal("旅人", detail.Messages.Single(item => item.Id == message).Identity!.Name);
        Assert.Equal("记录者", detail.Messages.Single(item => item.Id == secondMessage).Identity!.Name);
        var changed = (await second.GetFromJsonAsync<TavernContextInspection>(path + $"/context?expectedVersion=3&personaSettingsVersion=3&personaId={last.Id:D}"))!;
        var insertion = Assert.Single(changed.Items, item => item.Kind == "persona.description");
        Assert.Equal("assistant", insertion.Role);
        Assert.Equal("Second description", insertion.Content);
        Assert.Equal("旅人", changed.Items.Single(item => item.MessageId == message).Name);
        Assert.True(Array.IndexOf(changed.Items, insertion) < Array.FindIndex(changed.Items, item => item.MessageId == secondMessage));
        Assert.NotEqual(initial.SnapshotHash, changed.SnapshotHash);
        var branch = Guid.NewGuid();
        using (var response = await owner.PutAsJsonAsync(path + $"/branches/{branch:D}", new CreateTavernBranch(3, secondMessage, "Identity branch", "branch")))
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var copy = Guid.NewGuid();
        using (var response = await owner.PostAsJsonAsync(path + $"/messages/{message:D}/copies", new CopyTavernMessage(copy, 3)))
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        detail = (await second.GetFromJsonAsync<TavernConversationDetail>(path))!;
        Assert.Equal("旅人", detail.Messages.Single(item => item.Id == copy).Identity!.Name);
        using (var response = await owner.PutAsJsonAsync(path + "/persona-sync", new SyncTavernPersona(3, new(last.Id, 3))))
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        using (var response = await owner.PutAsJsonAsync(path + "/persona-sync", new SyncTavernPersona(4, new(first.Id, 2))))
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        using (var response = await owner.PutAsJsonAsync(path + "/persona-sync", new SyncTavernPersona(4, new(last.Id, 3))))
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        detail = (await second.GetFromJsonAsync<TavernConversationDetail>(path))!;
        Assert.Null(detail.Messages.Single(item => item.Speaker == "character").Identity);
        Assert.All(detail.Messages.Where(item => item.Speaker == "user"), item => Assert.Equal("记录者", item.Identity!.Name));
        var fork = (await second.GetFromJsonAsync<TavernConversationDetail>($"/api/v1/ai/conversations/{branch:D}"))!;
        Assert.Equal("旅人", fork.Messages.First(item => item.Speaker == "user").Identity!.Name);
        var text = await second.GetStringAsync(path + "/transcript.txt?expectedVersion=5");
        Assert.Contains("记录者\nFirst speaker", text, StringComparison.Ordinal);
        var jsonl = await second.GetStringAsync(path + "/archive.jsonl?expectedVersion=5");
        var exported = jsonl.Split('\n', StringSplitOptions.RemoveEmptyEntries).Skip(1).Select(line => JsonDocument.Parse(line)).ToArray();
        try { Assert.All(exported.Where(doc => doc.RootElement.GetProperty("is_user").GetBoolean()), doc => Assert.Equal("记录者", doc.RootElement.GetProperty("name").GetString())); }
        finally { foreach (var doc in exported) doc.Dispose(); }
        using (var response = await owner.PutAsJsonAsync(endpoint, new SaveTavernPersonas(3, draft with { Personas = [last], ActiveId = null })))
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(last.Id, (await second.GetFromJsonAsync<TavernContextInspection>(path + "/context?expectedVersion=5"))!.PersonaId);
        foreach (var position in new[] { "none", "top-author-note", "bottom-author-note" })
        {
            var state = (await owner.GetFromJsonAsync<TavernPersonaSettings>(endpoint))!;
            using var response = await owner.PutAsJsonAsync(endpoint, new SaveTavernPersonas(state.Version,
                new([last with { Position = position }], null, last.Id)));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.DoesNotContain((await second.GetFromJsonAsync<TavernContextInspection>(path + "/context?expectedVersion=5"))!.Items,
                item => item.Kind == "persona.description");
        }
        saved = (await owner.GetFromJsonAsync<TavernPersonaSettings>(endpoint))!;
        using (var response = await owner.PutAsJsonAsync(endpoint, new SaveTavernPersonas(saved.Version, new([], null, null))))
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        detail = (await second.GetFromJsonAsync<TavernConversationDetail>(path))!;
        Assert.Equal("记录者", detail.Messages.Single(item => item.Id == message).Identity!.Name);
        var empty = (await owner.GetFromJsonAsync<TavernPersonaSettings>(endpoint))!;
        var anonymousPersonaMessage = new AppendTavernMessage(Guid.NewGuid(), 5, "No selected persona", new(null, empty.Version));
        using (var response = await owner.PostAsJsonAsync(path + "/messages", anonymousPersonaMessage))
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using (var response = await owner.PutAsJsonAsync(endpoint, new SaveTavernPersonas(empty.Version, new([first], first.Id, null))))
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using (var response = await owner.PostAsJsonAsync(path + "/messages", anonymousPersonaMessage))
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using (var response = await owner.PostAsJsonAsync(path + "/messages", anonymousPersonaMessage with { Id = Guid.NewGuid(), ExpectedVersion = 6 }))
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        detail = (await second.GetFromJsonAsync<TavernConversationDetail>(path))!;
        Assert.Equal("我", detail.Messages.Single(item => item.Id == anonymousPersonaMessage.Id).Identity!.Name);
        Assert.Null(detail.Messages.Single(item => item.Id == anonymousPersonaMessage.Id).Identity!.Id);
    }
}
