using System.Net;
using System.Net.Http.Json;
using WhaleDeck.Application.Services;
using Microsoft.EntityFrameworkCore;
using WhaleDeck.Infrastructure.Persistence;

namespace WhaleDeck.IntegrationTests;

public sealed partial class NativeTavernCharacterTests
{
    private static async Task VerifyPersonaCommitDenial(PlatformDbContext db)
    {
        var token = CancellationToken.None;
        const string subject = "tavern-http-owner";
        var chats = new TavernConversationRepository(db);
        var personas = new TavernPersonaRepository(db);
        var chat = (await chats.ListAsync(subject, null, 0, 1, token)).Items[0];
        var settings = await personas.ReadAsync(subject, token);
        var target = settings.Draft.Personas!.First(item => item.Id != chat.PersonaId).Id;
        var actor = Actor(subject) with { TraceId = "persona-binding-commit-denied" };
        var guarded = false;
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => personas.BindChatAsync(actor, chat.Id,
            new(settings.Version, chat.Version, target), DateTimeOffset.UtcNow, _ =>
            {
                guarded = true;
                return Task.FromException(new UnauthorizedAccessException("TAVERN_USE_NOT_GRANTED"));
            }, token));
        Assert.True(guarded);
        var unchanged = (await chats.ReadAsync(subject, chat.Id, null, null, token))!.Conversation;
        Assert.Equal(chat.PersonaId, unchanged.PersonaId); Assert.Equal(chat.Version, unchanged.Version);
        guarded = false;
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => personas.SaveAsync(actor,
            new(settings.Version, settings.Draft with { ActiveId = target }), DateTimeOffset.UtcNow, _ =>
            {
                guarded = true;
                return Task.FromException(new UnauthorizedAccessException("TAVERN_USE_NOT_GRANTED"));
            }, token));
        Assert.True(guarded);
        var restored = await personas.ReadAsync(subject, token);
        Assert.Equal(settings.Version, restored.Version); Assert.Equal(settings.Draft.ActiveId, restored.Draft.ActiveId);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => personas.RestoreAsync(actor,
            new(settings.Version, settings.Draft with { ActiveId = target }), null, null, DateTimeOffset.UtcNow,
            _ => Task.FromException(new UnauthorizedAccessException("TAVERN_USE_NOT_GRANTED")), token));
        restored = await personas.ReadAsync(subject, token);
        Assert.Equal(settings.Version, restored.Version); Assert.Equal(settings.Draft.ActiveId, restored.Draft.ActiveId);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => personas.ExportAsync(actor, DateTimeOffset.UtcNow,
            _ => Task.FromException(new UnauthorizedAccessException("TAVERN_USE_NOT_GRANTED")), token));
        Assert.False(await db.AuditEvents.AnyAsync(row => row.TraceId == actor.TraceId, token));
    }

    private static async Task VerifyPersonaBindings(HttpClient owner, HttpClient other, HttpClient anonymous, HttpClient denied)
    {
        const string endpoint = "/api/v1/tavern/personas";
        var one = new TavernPersona(Guid.NewGuid(), "绑定旅人", "", "First persona", "prompt", 2, "system");
        var two = one with { Id = Guid.NewGuid(), Name = "默认记录者" };
        var three = one with { Id = Guid.NewGuid(), Name = "角色联络人" };
        var role = Guid.NewGuid();
        using (var response = await owner.PutAsJsonAsync($"/api/v1/tavern/characters/{role:D}",
            new SaveTavernCharacter(0, new("绑定角色", "", "", "", "", [], "")))) Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        await Save(new([one, two, three], one.Id, two.Id, [], false, false));
        var chat = await Create();
        using (var request = new HttpRequestMessage(HttpMethod.Post, EnterPath(chat.Id)) { Content = JsonContent.Create(new EnterTavernPersona(0)) })
        {
            request.Headers.Add("Origin", anonymous.BaseAddress!.GetLeftPart(UriPartial.Authority));
            using var response = await anonymous.SendAsync(request); Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }
        var deniedCsrf = (await denied.GetFromJsonAsync<CsrfToken>("/test/csrf"))!;
        using (var request = new HttpRequestMessage(HttpMethod.Post, EnterPath(chat.Id)) { Content = JsonContent.Create(new EnterTavernPersona(0)) })
        {
            request.Headers.Add("Origin", denied.BaseAddress!.GetLeftPart(UriPartial.Authority)); request.Headers.Add(CsrfHeader, deniedCsrf.Token);
            using var response = await denied.SendAsync(request); Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }
        var entry = await Enter(chat);
        Assert.Equal("default", entry.Reason); Assert.Equal(two.Id, entry.SelectedId);
        var state = await Save(entry.Settings.Draft with { ActiveId = one.Id }, entry.Conversation);
        var message = Guid.NewGuid();
        using (var response = await owner.PostAsJsonAsync(ChatPath(chat.Id) + "/messages",
            new AppendTavernMessage(message, chat.Version, "旧身份保留", new(one.Id, state.Version))))
        { Assert.Equal(HttpStatusCode.OK, response.StatusCode); chat = (await response.Content.ReadFromJsonAsync<TavernConversation>())!; }
        var explicitContext = (await owner.GetFromJsonAsync<TavernContextInspection>(ChatPath(chat.Id) + $"/context?expectedVersion={chat.Version}&personaSettingsVersion={state.Version}&personaId={one.Id:D}"))!;
        Assert.Equal(one.Id, explicitContext.PersonaId);
        Assert.Equal(two.Id, (await owner.GetFromJsonAsync<TavernContextInspection>(ChatPath(chat.Id) + $"/context?expectedVersion={chat.Version}"))!.PersonaId);
        entry = await Enter(chat); Assert.Equal(two.Id, entry.SelectedId);
        entry = await Bind(entry.Conversation, one.Id);
        Assert.Equal(one.Id, entry.Conversation.PersonaId);
        entry = await Enter(entry.Conversation); Assert.Equal("chat", entry.Reason); Assert.Equal(one.Id, entry.SelectedId);
        state = await Save(entry.Settings.Draft with { CharacterConnections = [new(role, three.Id)] });
        entry = await Enter(entry.Conversation); Assert.Equal(one.Id, entry.SelectedId);
        entry = await Bind(entry.Conversation, null);
        entry = await Enter(entry.Conversation); Assert.Equal("character", entry.Reason); Assert.Equal(three.Id, entry.SelectedId);
        state = await Save(entry.Settings.Draft with { ActiveId = two.Id, AutoLock = true }, entry.Conversation);
        chat = (await Read(chat.Id)).Conversation;
        Assert.Equal(two.Id, chat.PersonaId);
        var createdLocked = await Create(); Assert.Equal(three.Id, createdLocked.PersonaId);
        entry = await Enter(createdLocked); Assert.Equal("chat", entry.Reason); Assert.Equal(three.Id, entry.SelectedId);
        state = await Save(entry.Settings.Draft with
        {
            AutoLock = false,
            ActiveId = two.Id,
            AllowMultipleCharacterConnections = true,
            CharacterConnections = [new(role, one.Id), new(role, three.Id)]
        });
        var multiple = await Create(); Assert.Null(multiple.PersonaId);
        entry = await Enter(multiple); Assert.Equal("choice", entry.Reason); Assert.Equal([one.Id, three.Id], entry.Choices);
        using (var response = await owner.PostAsJsonAsync(EnterPath(multiple.Id), new EnterTavernPersona(entry.Settings.Version, two.Id)))
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using (var response = await owner.PostAsJsonAsync(ChatPath(multiple.Id) + "/messages", new AppendTavernMessage(Guid.NewGuid(), multiple.Version, "必须选择")))
        { Assert.Equal(HttpStatusCode.Conflict, response.StatusCode); Assert.Contains("TAVERN_PERSONA_CHOICE_REQUIRED", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal); }
        using (var response = await owner.GetAsync(ChatPath(multiple.Id) + $"/context?expectedVersion={multiple.Version}"))
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var competing = await Task.WhenAll(owner.PostAsJsonAsync(EnterPath(multiple.Id), new EnterTavernPersona(entry.Settings.Version, one.Id)),
            owner.PostAsJsonAsync(EnterPath(multiple.Id), new EnterTavernPersona(entry.Settings.Version, three.Id)));
        try { Assert.Single(competing, response => response.StatusCode == HttpStatusCode.OK); Assert.Single(competing, response => response.StatusCode == HttpStatusCode.Conflict); }
        finally { foreach (var response in competing) response.Dispose(); }
        entry = await Enter(multiple); Assert.Equal(2, entry.Choices.Length);
        await Save(entry.Settings.Draft with { AutoLock = true });
        entry = await Enter(multiple, one.Id); Assert.Equal(one.Id, entry.Conversation.PersonaId);
        var noRepeat = await Enter(entry.Conversation); Assert.Empty(noRepeat.Choices); Assert.Equal("chat", noRepeat.Reason);
        multiple = noRepeat.Conversation;
        var branchMessage = Guid.NewGuid();
        using (var response = await owner.PostAsJsonAsync(ChatPath(multiple.Id) + "/messages",
            new AppendTavernMessage(branchMessage, multiple.Version, "分支身份", new(one.Id, noRepeat.Settings.Version))))
        { Assert.Equal(HttpStatusCode.OK, response.StatusCode); multiple = (await response.Content.ReadFromJsonAsync<TavernConversation>())!; }
        var copies = new List<TavernConversation>();
        foreach (var kind in new[] { "branch", "checkpoint" })
        {
            using var response = await owner.PutAsJsonAsync(ChatPath(multiple.Id) + $"/branches/{Guid.NewGuid():D}",
                new CreateTavernBranch(multiple.Version, branchMessage, "绑定的分支", kind));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var copy = (await response.Content.ReadFromJsonAsync<TavernConversation>())!;
            Assert.Equal(one.Id, copy.PersonaId); copies.Add(copy);
        }
        var archive = await owner.GetStringAsync(ChatPath(multiple.Id) + $"/archive.jsonl?expectedVersion={multiple.Version}");
        var imported = Guid.NewGuid();
        using (var content = new StringContent(archive, System.Text.Encoding.UTF8, "application/x-ndjson"))
        using (var response = await owner.PutAsync(ChatPath(imported) + $"/archive.jsonl?characterId={role:D}", content))
        { Assert.Equal(HttpStatusCode.OK, response.StatusCode); Assert.Equal(one.Id, (await response.Content.ReadFromJsonAsync<TavernConversation>())!.PersonaId); }
        var foreignState = (await other.GetFromJsonAsync<TavernPersonaSettings>(endpoint))!;
        using (var response = await other.PostAsJsonAsync(EnterPath(multiple.Id), new EnterTavernPersona(foreignState.Version)))
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        using (var response = await other.PutAsJsonAsync(endpoint + $"/conversations/{multiple.Id:D}/binding",
            new BindTavernChatPersona(foreignState.Version, multiple.Version, null))) Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        var foreignDraft = foreignState.Draft with { CharacterConnections = [new(role, foreignState.Draft.Personas![0].Id)] };
        using (var response = await other.PutAsJsonAsync(endpoint, new SaveTavernPersonas(foreignState.Version, foreignDraft)))
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        state = await State();
        using (var response = await owner.PutAsJsonAsync(endpoint, new SaveTavernPersonas(state.Version,
            state.Draft with { AllowMultipleCharacterConnections = false }))) Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        // Older clients omit new preference fields. Retain them, while deleting references to removed personas.
        await Save(new([two, three], two.Id, two.Id));
        state = await State(); Assert.True(state.Draft.AutoLock); Assert.True(state.Draft.AllowMultipleCharacterConnections);
        Assert.All(state.Draft.CharacterConnections!, connection => Assert.NotEqual(one.Id, connection.PersonaId));
        foreach (var copy in copies.Append(multiple))
        {
            var cleared = await Read(copy.Id); Assert.Null(cleared.Conversation.PersonaId); Assert.True(cleared.Conversation.Version > copy.Version);
            Assert.Equal(one.Name, cleared.Messages.Single().Identity!.Name);
        }
        await Save(state.Draft with { Personas = [one, two, three] });
        Assert.Null((await Read(multiple.Id)).Conversation.PersonaId);
        state = await State();
        using (var response = await owner.PutAsJsonAsync(endpoint + $"/conversations/{chat.Id:D}/binding",
            new BindTavernChatPersona(state.Version, 1, one.Id))) Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var staleRole = Guid.NewGuid();
        using (var response = await owner.PutAsJsonAsync($"/api/v1/tavern/characters/{staleRole:D}",
            new SaveTavernCharacter(0, new("即将删除", "", "", "", "", [], "")))) Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        state = await Save(state.Draft with { CharacterConnections = [new(staleRole, three.Id)] });
        using (var response = await owner.DeleteAsync($"/api/v1/tavern/characters/{staleRole:D}?expectedVersion=1")) Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        state = await Save(state.Draft);
        Assert.Empty(state.Draft.CharacterConnections!);

        async Task<TavernPersonaSettings> State() => (await owner.GetFromJsonAsync<TavernPersonaSettings>(endpoint))!;
        async Task<TavernConversationDetail> Read(Guid id) => (await owner.GetFromJsonAsync<TavernConversationDetail>(ChatPath(id)))!;
        async Task<TavernPersonaSettings> Save(TavernPersonaDraft draft, TavernConversation? current = null)
        {
            var saved = await State();
            using var response = await owner.PutAsJsonAsync(endpoint, new SaveTavernPersonas(saved.Version, draft, current?.Id, current?.Version));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return (await response.Content.ReadFromJsonAsync<TavernPersonaSettings>())!;
        }
        async Task<TavernConversation> Create()
        {
            using var response = await owner.PutAsJsonAsync(ChatPath(Guid.NewGuid()), new CreateTavernConversation(role, "绑定验收"));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return (await response.Content.ReadFromJsonAsync<TavernConversation>())!;
        }
        async Task<TavernPersonaEntry> Enter(TavernConversation current, Guid? choice = null)
        {
            var saved = await State();
            using var response = await owner.PostAsJsonAsync(EnterPath(current.Id), new EnterTavernPersona(saved.Version, choice));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return (await response.Content.ReadFromJsonAsync<TavernPersonaEntry>())!;
        }
        async Task<TavernPersonaEntry> Bind(TavernConversation current, Guid? id)
        {
            var saved = await State();
            using var response = await owner.PutAsJsonAsync(endpoint + $"/conversations/{current.Id:D}/binding", new BindTavernChatPersona(saved.Version, current.Version, id));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return (await response.Content.ReadFromJsonAsync<TavernPersonaEntry>())!;
        }
        static string ChatPath(Guid id) => $"/api/v1/ai/conversations/{id:D}";
        static string EnterPath(Guid id) => $"/api/v1/tavern/personas/conversations/{id:D}/enter";
    }
}
