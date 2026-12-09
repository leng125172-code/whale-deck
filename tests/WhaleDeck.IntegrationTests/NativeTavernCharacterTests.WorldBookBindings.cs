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
    private static async Task VerifyWorldBookBindings(HttpClient owner, HttpClient other, HttpClient anonymous, HttpClient denied, PlatformDbContext db)
    {
        const string endpoint = "/api/v1/tavern/worldbooks";
        const string personasPath = "/api/v1/tavern/personas";
        var books = (await owner.GetFromJsonAsync<TavernWorldBookPage>(endpoint + "?take=100"))!.Items;
        var first = books[0]; var second = books[1];
        var foreignBook = (await other.GetFromJsonAsync<TavernWorldBookPage>(endpoint + "?take=100"))!.Items[0];
        var character = Guid.NewGuid(); var chat = Guid.NewGuid(); var persona = Guid.NewGuid();
        var rolePath = $"/api/v1/tavern/characters/{character:D}";
        var roleDraft = new TavernCharacterDraft("连接的角色", "连接的描述", "", "", "", [], "");
        using (var response = await owner.PutAsJsonAsync(rolePath, new SaveTavernCharacter(0, roleDraft))) Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using (var response = await owner.PutAsJsonAsync($"/api/v1/ai/conversations/{chat:D}", new CreateTavernConversation(character, "连接的聊天"))) Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var previous = (await owner.GetFromJsonAsync<TavernPersonaSettings>(personasPath))!;
        var identity = new TavernPersona(persona, "连接的 Persona", "", "", "prompt", 2, "system");
        using (var response = await owner.PutAsJsonAsync(personasPath, new SaveTavernPersonas(previous.Version, previous.Draft with { Personas = [.. previous.Draft.Personas!, identity] }))) Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var settings = (await owner.GetFromJsonAsync<TavernPersonaSettings>(personasPath))!;

        string Path(string scope, Guid target) => $"{endpoint}/bindings/{scope}/{target:D}";
        async Task<TavernWorldBookBinding> Read(string scope, Guid target) => (await owner.GetFromJsonAsync<TavernWorldBookBinding>(Path(scope, target)))!;
        async Task<TavernWorldBookBinding> Bind(string scope, Guid target, Guid[] selected, Guid? primary = null)
        {
            var old = await Read(scope, target);
            using var response = await owner.PutAsJsonAsync(Path(scope, target), new SaveTavernWorldBookBinding(old.Version, old.TargetVersion, selected, primary));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return (await response.Content.ReadFromJsonAsync<TavernWorldBookBinding>())!;
        }
        var globalPath = Path("global", Guid.Empty);
        using (var response = await anonymous.GetAsync(globalPath)) Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        using (var response = await denied.GetAsync(globalPath)) Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        using (var response = await owner.GetAsync(Path("unknown", character))) Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using (var response = await owner.GetAsync(Path("global", character))) Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using (var response = await other.GetAsync(Path("character", character))) Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        using (var response = await other.GetAsync(Path("chat", chat))) Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        using (var response = await other.GetAsync(Path("persona", persona))) Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        using (var response = await owner.GetAsync(globalPath)) Assert.True(response.Headers.CacheControl!.NoStore);
        var global = await Bind("global", Guid.Empty, [second.Id, first.Id]);
        Assert.Equal([second.Id, first.Id], global.BookIds); Assert.Equal(0, global.TargetVersion);
        Assert.DoesNotContain(global.AvailableBooks, item => item.Id == foreignBook.Id);
        var role = await Bind("character", character, [first.Id, second.Id], first.Id); Assert.Equal(1, role.TargetVersion); Assert.Equal(first.Id, role.PrimaryBookId);
        var personal = await Bind("persona", persona, [first.Id]); Assert.Equal(settings.Version, personal.TargetVersion);
        await Bind("chat", chat, [first.Id]);
        foreach (var selected in new[] { new[] { first.Id, first.Id }, new[] { Guid.Empty } })
            using (var response = await owner.PutAsJsonAsync(globalPath, new SaveTavernWorldBookBinding(global.Version, 0, selected))) Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using (var response = await owner.PutAsJsonAsync(Path("chat", chat), new SaveTavernWorldBookBinding(1, 1, [first.Id, second.Id]))) Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using (var response = await owner.PutAsJsonAsync(globalPath, new SaveTavernWorldBookBinding(global.Version, 0, [first.Id], first.Id))) Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using (var response = await owner.PutAsJsonAsync(Path("character", character), new SaveTavernWorldBookBinding(role.Version, role.TargetVersion, [first.Id], second.Id))) Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using (var response = await owner.PutAsJsonAsync(globalPath, new SaveTavernWorldBookBinding(global.Version, 0, [foreignBook.Id]))) Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        using (var response = await owner.PutAsJsonAsync(globalPath, new SaveTavernWorldBookBinding(0, 0, []))) Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        using (var request = new HttpRequestMessage(HttpMethod.Put, globalPath) { Content = JsonContent.Create(new SaveTavernWorldBookBinding(global.Version, 0, [])) })
        { request.Headers.Add("Origin", "http://outside.example"); using var response = await owner.SendAsync(request); Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode); }
        var competing = await Task.WhenAll(owner.PutAsJsonAsync(globalPath, new SaveTavernWorldBookBinding(global.Version, 0, [first.Id])),
            owner.PutAsJsonAsync(globalPath, new SaveTavernWorldBookBinding(global.Version, 0, [second.Id])));
        try { Assert.Single(competing, response => response.StatusCode == HttpStatusCode.OK); Assert.Single(competing, response => response.StatusCode == HttpStatusCode.Conflict); }
        finally { foreach (var response in competing) response.Dispose(); }
        global = await Bind("global", Guid.Empty, [first.Id, second.Id]);
        using (var response = await owner.PutAsJsonAsync(rolePath, new SaveTavernCharacter(1, roleDraft with { Description = "期间编辑角色" }))) Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using (var response = await owner.PutAsJsonAsync(Path("character", character), new SaveTavernWorldBookBinding(role.Version, role.TargetVersion, []))) Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal([first.Id, second.Id], (await Read("character", character)).BookIds);

        var repository = new TavernWorldBookBindingRepository(db);
        var actor = Actor("tavern-http-owner") with { TraceId = "worldbook-binding-commit-denied" };
        static Task Refuse(CancellationToken _) => Task.FromException(new UnauthorizedAccessException("TAVERN_USE_NOT_GRANTED"));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => repository.SaveAsync(actor, "global", Guid.Empty,
            new(global.Version, 0, []), DateTimeOffset.UtcNow, Refuse, CancellationToken.None));
        Assert.False(await db.AuditEvents.AnyAsync(row => row.TraceId == actor.TraceId));
        Assert.Equal(global.Version, (await Read("global", Guid.Empty)).Version);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => new TavernWorldBookRepository(db).DeleteAsync(actor, first.Id,
            first.Version, DateTimeOffset.UtcNow, Refuse, CancellationToken.None));
        var afterDeniedCascade = await Read("character", character);
        Assert.Equal(first.Id, afterDeniedCascade.PrimaryBookId); Assert.Equal(role.Version, afterDeniedCascade.Version);
        Assert.Equal([first.Id, second.Id], afterDeniedCascade.BookIds);
        Assert.False(await db.AuditEvents.AnyAsync(row => row.TraceId == actor.TraceId));

        await VerifyWorldBookContext(owner, other, anonymous, denied, db, character, chat, persona, settings.Version, first.Id, second.Id);
        global = await Read("global", Guid.Empty);
        role = await Read("character", character);

        // Branches and checkpoints snapshot the binding; changing the parent does not change either child.
        var message = Guid.NewGuid();
        using (var response = await owner.PostAsJsonAsync($"/api/v1/ai/conversations/{chat:D}/messages", new AppendTavernMessage(message, 1, "分支切点"))) Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var children = new List<Guid>();
        foreach (var kind in new[] { "branch", "checkpoint" })
        {
            var child = Guid.NewGuid(); children.Add(child);
            using var response = await owner.PutAsJsonAsync($"/api/v1/ai/conversations/{chat:D}/branches/{child:D}", new CreateTavernBranch(2, message, kind, kind));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode); Assert.Equal([first.Id], (await Read("chat", child)).BookIds);
        }
        await Bind("chat", chat, [second.Id]);
        Assert.All(children, child => Assert.NotEqual(chat, child));
        foreach (var child in children) Assert.Equal([first.Id], (await Read("chat", child)).BookIds);
        var archive = await owner.GetByteArrayAsync($"/api/v1/ai/conversations/{chat:D}/archive.jsonl?expectedVersion=2");
        using (var header = JsonDocument.Parse(Encoding.UTF8.GetString(archive).Split('\n')[0]))
            Assert.Equal(second.Id, Guid.Parse(Assert.Single(header.RootElement.GetProperty("chat_metadata").GetProperty("whaledeck").GetProperty("worldbook_ids").EnumerateArray()).GetString()!));
        var imported = Guid.NewGuid();
        using (var content = new ByteArrayContent(archive))
        { content.Headers.ContentType = new("application/x-ndjson"); using var response = await owner.PutAsync($"/api/v1/ai/conversations/{imported:D}/archive.jsonl?characterId={character:D}", content); Assert.Equal(HttpStatusCode.OK, response.StatusCode); }
        Assert.Equal([second.Id], (await Read("chat", imported)).BookIds);
        var foreignRole = Guid.NewGuid();
        using (var response = await other.PutAsJsonAsync($"/api/v1/tavern/characters/{foreignRole:D}", new SaveTavernCharacter(0, roleDraft))) Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var foreignChat = Guid.NewGuid();
        using (var content = new ByteArrayContent(archive))
        { content.Headers.ContentType = new("application/x-ndjson"); using var response = await other.PutAsync($"/api/v1/ai/conversations/{foreignChat:D}/archive.jsonl?characterId={foreignRole:D}", content); Assert.Equal(HttpStatusCode.OK, response.StatusCode); }
        var foreignSelection = (await other.GetFromJsonAsync<TavernWorldBookBinding>(Path("chat", foreignChat)))!;
        Assert.Empty(foreignSelection.BookIds); // A copied UUID in an external file is never permission to an owner's book.

        // Removal clears the old identity's selection before an explicit same-ID recreation.
        settings = (await owner.GetFromJsonAsync<TavernPersonaSettings>(personasPath))!;
        using (var response = await owner.PutAsJsonAsync(personasPath, new SaveTavernPersonas(settings.Version, previous.Draft))) Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using (var response = await owner.GetAsync(Path("persona", persona))) Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        settings = (await owner.GetFromJsonAsync<TavernPersonaSettings>(personasPath))!;
        using (var response = await owner.PutAsJsonAsync(personasPath, new SaveTavernPersonas(settings.Version, settings.Draft with { Personas = [.. settings.Draft.Personas!, identity] }))) Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var recreated = await Read("persona", persona); Assert.Empty(recreated.BookIds); Assert.True(recreated.Version > personal.Version);
        using (var response = await owner.PutAsJsonAsync(Path("persona", persona), new SaveTavernWorldBookBinding(personal.Version, personal.TargetVersion, [first.Id]))) Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        await Bind("persona", persona, [first.Id]);
        // Deletion and a racing binding write cannot leave a reference to the removed book.
        var deletion = owner.DeleteAsync($"{endpoint}/{first.Id:D}?expectedVersion={first.Version}");
        var binding = owner.PutAsJsonAsync(globalPath, new SaveTavernWorldBookBinding(global.Version, 0, [first.Id]));
        using (var response = await deletion) Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        using (var response = await binding) Assert.Contains(response.StatusCode, new[] { HttpStatusCode.OK, HttpStatusCode.Conflict, HttpStatusCode.NotFound });
        foreach (var (scope, target) in new[] { ("global", Guid.Empty), ("character", character), ("persona", persona), ("chat", chat), ("chat", imported), ("chat", children[0]), ("chat", children[1]) })
            Assert.DoesNotContain(first.Id, (await Read(scope, target)).BookIds);
        var afterPrimaryRemoval = await Read("character", character);
        Assert.Null(afterPrimaryRemoval.PrimaryBookId); Assert.Equal([second.Id], afterPrimaryRemoval.BookIds);
        using (var response = await owner.DeleteAsync($"/api/v1/ai/conversations/{chat:D}?expectedVersion=2")) Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        using (var response = await owner.GetAsync(Path("chat", chat))) Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        using (var response = await owner.DeleteAsync(rolePath + "?expectedVersion=2")) Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        using (var response = await owner.GetAsync(Path("character", character))) Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        settings = (await owner.GetFromJsonAsync<TavernPersonaSettings>(personasPath))!;
        using (var response = await owner.PutAsJsonAsync(personasPath, new SaveTavernPersonas(settings.Version, previous.Draft))) Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var audit = await db.AuditEvents.AsNoTracking().Where(row => row.Action == "tavern.worldbook.bind").ToArrayAsync();
        Assert.NotEmpty(audit); Assert.All(audit, row => { Assert.Null(row.DetailJson); Assert.Equal("tavern-worldbook-binding", row.TargetType); });
    }
}
