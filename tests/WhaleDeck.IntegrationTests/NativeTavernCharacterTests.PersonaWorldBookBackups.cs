using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using WhaleDeck.Application.Services;
using WhaleDeck.Infrastructure.Persistence;

namespace WhaleDeck.IntegrationTests;

public sealed partial class NativeTavernCharacterTests
{
    private static async Task VerifyPersonaWorldBookBackups(HttpClient owner, HttpClient peer, PlatformDbContext db)
    {
        const string path = "/api/v1/tavern/personas";
        const string booksPath = "/api/v1/tavern/worldbooks";
        var state = (await owner.GetFromJsonAsync<TavernPersonaSettings>(path))!;
        var persona = new TavernPersona(Guid.NewGuid(), "世界书备份身份", "", "私有描述", "prompt", 4, "system");
        using (var response = await owner.PutAsJsonAsync(path, new SaveTavernPersonas(state.Version,
            state.Draft with { Personas = [.. state.Draft.Personas!, persona] }))) Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var book = Guid.NewGuid();
        var draft = new TavernWorldBookDraft("备份引用书", "正文不会进入身份备份", [new(0, ["key"], [], "标题", "private-book-body-not-in-persona-backup")]);
        using (var response = await owner.PutAsJsonAsync(booksPath + $"/{book:D}", new SaveTavernWorldBook(0, draft))) Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var bindingPath = booksPath + $"/bindings/persona/{persona.Id:D}";
        async Task Bind(Guid? id)
        {
            var binding = (await owner.GetFromJsonAsync<TavernWorldBookBinding>(bindingPath))!;
            using var response = await owner.PutAsJsonAsync(bindingPath,
                new SaveTavernWorldBookBinding(binding.Version, binding.TargetVersion, id.HasValue ? [id.Value] : []));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }
        async Task<TavernPersonaRestoreResult> Restore(JsonElement backup, int skipped = 0)
        {
            state = (await owner.GetFromJsonAsync<TavernPersonaSettings>(path))!;
            using var response = await owner.PostAsJsonAsync(path + "/restore", new RestoreTavernPersonas(state.Version, backup, state.WorldBookBindings));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var result = (await response.Content.ReadFromJsonAsync<TavernPersonaRestoreResult>())!;
            Assert.Equal(skipped, result.SkippedWorldBookConnections);
            state = result.Settings;
            return result;
        }
        await Bind(book);
        var backup = await owner.GetFromJsonAsync<JsonElement>(path + "/backup");
        Assert.Equal(2, backup.GetProperty("schemaVersion").GetInt32());
        Assert.DoesNotContain("private-book-body-not-in-persona-backup", backup.GetRawText(), StringComparison.Ordinal);
        Assert.Contains(TavernPersonas.ParseConfigurationBackup(backup).WorldBooks!, item => item.PersonaId == persona.Id && item.BookId == book);
        state = (await owner.GetFromJsonAsync<TavernPersonaSettings>(path))!;
        var before = state;
        await Bind(null);
        // A binding edit does not change the Persona settings version, so the second compare is essential.
        Assert.Equal(before.Version, (await owner.GetFromJsonAsync<TavernPersonaSettings>(path))!.Version);
        using (var response = await owner.PostAsJsonAsync(path + "/restore", new RestoreTavernPersonas(before.Version, backup, before.WorldBookBindings)))
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Empty((await owner.GetFromJsonAsync<TavernWorldBookBinding>(bindingPath))!.BookIds);
        using (var response = await owner.PostAsJsonAsync(path + "/restore", new RestoreTavernPersonas(before.Version, backup)))
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        await Restore(backup);
        Assert.Equal([book], (await owner.GetFromJsonAsync<TavernWorldBookBinding>(bindingPath))!.BookIds);
        // Explicit empty v2 connections remove current bindings, while v1 leaves surviving identities alone.
        var envelope = TavernPersonas.ParseConfigurationBackup(backup);
        var emptyLinks = JsonSerializer.SerializeToElement(envelope with
        { WorldBooks = envelope.WorldBooks!.Select(item => item.PersonaId == persona.Id ? item with { BookId = null } : item).ToArray() }, JsonSerializerOptions.Web);
        await Restore(emptyLinks);
        Assert.Empty((await owner.GetFromJsonAsync<TavernWorldBookBinding>(bindingPath))!.BookIds);
        await Bind(book);
        var legacy = JsonSerializer.SerializeToElement(new TavernPersonaBackup("whaledeck.personas", 1, state.Draft), JsonSerializerOptions.Web);
        await Restore(legacy);
        Assert.Equal([book], (await owner.GetFromJsonAsync<TavernWorldBookBinding>(bindingPath))!.BookIds);
        var foreign = (await peer.GetFromJsonAsync<TavernPersonaSettings>(path))!;
        using (var response = await peer.PostAsJsonAsync(path + "/restore", new RestoreTavernPersonas(foreign.Version, backup, foreign.WorldBookBindings)))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var result = (await response.Content.ReadFromJsonAsync<TavernPersonaRestoreResult>())!;
            Assert.Equal(1, result.SkippedWorldBookConnections);
            Assert.Null(result.Settings.WorldBookBindings!.Single(item => item.PersonaId == persona.Id).BookId);
        }
        using (var response = await peer.GetAsync(booksPath + $"/{book:D}")) Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        state = (await owner.GetFromJsonAsync<TavernPersonaSettings>(path))!;
        var actor = Actor("tavern-http-owner") with { TraceId = "persona-worldbook-restore-commit-denied" };
        static Task Refuse(CancellationToken _) => Task.FromException(new UnauthorizedAccessException("TAVERN_USE_NOT_GRANTED"));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => new TavernPersonaRepository(db).RestoreAsync(actor,
            new(state.Version, envelope.Draft with { Personas = envelope.Draft.Personas!.Select(item => item.Id == persona.Id ? item with { Name = "must-rollback" } : item).ToArray() }),
            TavernPersonas.ParseConfigurationBackup(emptyLinks).WorldBooks, state.WorldBookBindings, DateTimeOffset.UtcNow, Refuse, CancellationToken.None));
        Assert.False(await db.AuditEvents.AnyAsync(row => row.TraceId == actor.TraceId));
        Assert.Equal(state.Version, (await owner.GetFromJsonAsync<TavernPersonaSettings>(path))!.Version);
        Assert.Equal([book], (await owner.GetFromJsonAsync<TavernWorldBookBinding>(bindingPath))!.BookIds);
        var competingBinding = (await owner.GetFromJsonAsync<TavernWorldBookBinding>(bindingPath))!;
        var competing = await Task.WhenAll(
            owner.PostAsJsonAsync(path + "/restore", new RestoreTavernPersonas(state.Version, emptyLinks, state.WorldBookBindings)),
            owner.PutAsJsonAsync(bindingPath, new SaveTavernWorldBookBinding(competingBinding.Version, competingBinding.TargetVersion, [])));
        try
        {
            Assert.Single(competing, response => response.StatusCode == HttpStatusCode.OK);
            Assert.Single(competing, response => response.StatusCode == HttpStatusCode.Conflict);
        }
        finally { foreach (var response in competing) response.Dispose(); }
        Assert.Empty((await owner.GetFromJsonAsync<TavernWorldBookBinding>(bindingPath))!.BookIds);
        using (var response = await owner.DeleteAsync(booksPath + $"/{book:D}?expectedVersion=1")) Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        await Restore(backup, 1);
        Assert.Empty((await owner.GetFromJsonAsync<TavernWorldBookBinding>(bindingPath))!.BookIds);
        using (var response = await owner.GetAsync(booksPath + $"/{book:D}")) Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        // Removed identity connections remain cleared even when a v1 backup later reintroduces its UUID.
        var removed = state.Draft with { Personas = state.Draft.Personas!.Where(item => item.Id != persona.Id).ToArray() };
        using (var response = await owner.PutAsJsonAsync(path, new SaveTavernPersonas(state.Version, removed))) Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        await Restore(legacy);
        Assert.Empty((await owner.GetFromJsonAsync<TavernWorldBookBinding>(bindingPath))!.BookIds);
    }
}
