using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using WhaleDeck.Application.Services;
using WhaleDeck.Infrastructure.Persistence;

namespace WhaleDeck.IntegrationTests;

public sealed partial class NativeTavernCharacterTests
{
    private static async Task VerifyPersonaConversions(HttpClient owner, HttpClient other, HttpClient anonymous, HttpClient denied, PlatformDbContext db)
    {
        const string endpoint = "/api/v1/tavern/personas";
        var character = Guid.NewGuid();
        var source = new TavernCharacterDraft("转换旅人", "{{char}} greets {{USER}}; {{personaChar}} stays.", "不复制性格", "不复制场景", "不复制开场", [], "不复制示例");
        var rolePath = $"/api/v1/tavern/characters/{character:D}";
        using (var response = await owner.PutAsJsonAsync(rolePath, new SaveTavernCharacter(0, source))) Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using (var png = PngContent(AnimatedCardFixture()))
        using (var response = await owner.PutAsync(rolePath + "/avatar.png?expectedVersion=1", png)) Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var path = endpoint + $"/characters/{character:D}/conversion";
        using (var response = await anonymous.GetAsync(path)) Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        using (var response = await denied.GetAsync(path)) Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        using (var response = await other.GetAsync(path)) Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        var preview = (await owner.GetFromJsonAsync<TavernPersonaConversionPreview>(path))!;
        Assert.Equal(source.Name, preview.Source.Name); Assert.Equal(source.Description, preview.Source.Description);
        Assert.Equal(2, preview.Source.Version); Assert.True(preview.Source.HasAvatar); Assert.True(preview.HasMacros); Assert.Empty(preview.Existing);
        var id = Guid.NewGuid();
        var command = new ConvertTavernCharacterPersona(preview.SettingsVersion, preview.Source.Version, id);
        using (var response = await owner.PostAsJsonAsync(path, command)) Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(preview.SettingsVersion, (await owner.GetFromJsonAsync<TavernPersonaSettings>(endpoint))!.Version);
        command = command with { SwapMacros = true };
        using (var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(command) })
        {
            request.Headers.Add("Origin", "http://outside.example");
            using var response = await owner.SendAsync(request); Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }
        var csrf = (await denied.GetFromJsonAsync<CsrfToken>("/test/csrf"))!;
        using (var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(command) })
        {
            request.Headers.Add("Origin", denied.BaseAddress!.GetLeftPart(UriPartial.Authority)); request.Headers.Add(CsrfHeader, csrf.Token);
            using var response = await denied.SendAsync(request); Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }
        using (var response = await other.PostAsJsonAsync(path, command with { ExpectedVersion = (await other.GetFromJsonAsync<TavernPersonaSettings>(endpoint))!.Version }))
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        TavernPersonaSettings state;
        using (var response = await owner.PostAsJsonAsync(path, command))
        { Assert.Equal(HttpStatusCode.OK, response.StatusCode); state = (await response.Content.ReadFromJsonAsync<TavernPersonaSettings>())!; }
        var persona = state.Draft.Personas!.Single(item => item.Id == id);
        Assert.Equal(source.Name, persona.Name); Assert.Equal("{{user}} greets {{char}}; {{personaChar}} stays.", persona.Description);
        Assert.Equal("", persona.Title); Assert.Equal("prompt", persona.Position); Assert.Equal(2, persona.Depth); Assert.Equal("system", persona.Role);
        Assert.Contains(id, state.AvatarIds!);
        var bytes = await owner.GetByteArrayAsync(endpoint + $"/{id:D}/avatar.png");
        Assert.Equal(await owner.GetByteArrayAsync(rolePath + "/avatar.png"), bytes);
        Assert.DoesNotContain(PngChunks(bytes), chunk => chunk.Type == "tEXt");
        var unchanged = (await owner.GetFromJsonAsync<TavernCharacter>(rolePath))!;
        Assert.Equal(2, unchanged.Version); Assert.Equal(JsonSerializer.Serialize(source), JsonSerializer.Serialize(unchanged.Draft));
        using (var response = await owner.PostAsJsonAsync(path, command)) Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        using (var response = await owner.PostAsJsonAsync(path, command with { ExpectedVersion = state.Version })) Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        using (var response = await owner.PostAsJsonAsync(path, command with { ExpectedVersion = state.Version, PersonaId = Guid.NewGuid(), ReplaceExisting = true }))
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        preview = (await owner.GetFromJsonAsync<TavernPersonaConversionPreview>(path))!;
        Assert.Equal(id, Assert.Single(preview.Existing).Id);
        var draft = state.Draft with { DefaultId = id, ActiveId = id, CharacterConnections = [new(character, id)], AutoLock = false };
        using (var response = await owner.PutAsJsonAsync(endpoint, new SaveTavernPersonas(state.Version, draft)))
        { Assert.Equal(HttpStatusCode.OK, response.StatusCode); state = (await response.Content.ReadFromJsonAsync<TavernPersonaSettings>())!; }
        var replace = command with { ExpectedVersion = state.Version, ReplaceExisting = true, SwapMacros = false };
        using (var response = await owner.PostAsJsonAsync(path, replace))
        { Assert.Equal(HttpStatusCode.OK, response.StatusCode); state = (await response.Content.ReadFromJsonAsync<TavernPersonaSettings>())!; }
        Assert.Equal(source.Description, state.Draft.Personas!.Single(item => item.Id == id).Description);
        Assert.Equal(id, state.Draft.DefaultId); Assert.Equal(id, state.Draft.ActiveId); Assert.Equal(new(character, id), Assert.Single(state.Draft.CharacterConnections!));
        var guardId = Guid.NewGuid();
        var actor = Actor("tavern-http-owner") with { TraceId = "persona-conversion-commit-denied" };
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => new TavernPersonaRepository(db).ConvertAsync(actor, character,
            replace with { ExpectedVersion = state.Version, PersonaId = guardId, ReplaceExisting = false }, DateTimeOffset.UtcNow,
            _ => Task.FromException(new UnauthorizedAccessException("TAVERN_USE_NOT_GRANTED")), CancellationToken.None));
        Assert.Equal(state.Version, (await owner.GetFromJsonAsync<TavernPersonaSettings>(endpoint))!.Version);
        Assert.False(await db.AuditEvents.AnyAsync(row => row.TraceId == actor.TraceId));
        Assert.Equal(0, await db.Database.SqlQuery<int>($"SELECT count(*)::integer AS \"Value\" FROM tavern_persona_avatars WHERE owner_subject = {actor.Subject} AND persona_id = {guardId}").SingleAsync());
        using (var response = await owner.DeleteAsync(rolePath + "/avatar.png?expectedVersion=2")) Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using (var response = await owner.PostAsJsonAsync(path, replace with { ExpectedVersion = state.Version })) Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        preview = (await owner.GetFromJsonAsync<TavernPersonaConversionPreview>(path))!;
        Assert.False(preview.Source.HasAvatar);
        replace = replace with { ExpectedVersion = state.Version, CharacterVersion = preview.Source.Version };
        var competing = await Task.WhenAll(owner.PostAsJsonAsync(path, replace), owner.PostAsJsonAsync(path, replace));
        try { Assert.Single(competing, response => response.StatusCode == HttpStatusCode.OK); Assert.Single(competing, response => response.StatusCode == HttpStatusCode.Conflict); }
        finally { foreach (var response in competing) response.Dispose(); }
        using (var response = await owner.GetAsync(endpoint + $"/{id:D}/avatar.png")) Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        state = (await owner.GetFromJsonAsync<TavernPersonaSettings>(endpoint))!;
        var second = Guid.NewGuid();
        using (var response = await owner.PostAsJsonAsync(path, replace with { ExpectedVersion = state.Version, PersonaId = second, ReplaceExisting = false }))
        { Assert.Equal(HttpStatusCode.OK, response.StatusCode); state = (await response.Content.ReadFromJsonAsync<TavernPersonaSettings>())!; }
        Assert.Equal(2, state.Draft.Personas!.Count(item => item.Name == source.Name));
        preview = (await owner.GetFromJsonAsync<TavernPersonaConversionPreview>(path))!; Assert.Equal(2, preview.Existing.Length);
        var audit = await db.AuditEvents.AsNoTracking().Where(row => row.Action == "tavern.persona.convert").ToArrayAsync();
        Assert.NotEmpty(audit); Assert.All(audit, row => { Assert.Null(row.DetailJson); Assert.Equal("tavern-persona", row.TargetType); Assert.True(Guid.TryParse(row.TargetId, out _)); });
        using (var response = await owner.DeleteAsync(rolePath + "?expectedVersion=3")) Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        using (var response = await owner.GetAsync(path)) Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        using (var response = await owner.PostAsJsonAsync(path, replace with { ExpectedVersion = state.Version })) Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        var peerRole = Guid.NewGuid();
        using (var response = await other.PutAsJsonAsync($"/api/v1/tavern/characters/{peerRole:D}",
            new SaveTavernCharacter(0, source with { Description = "Without identity macros" }))) Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var peerPath = endpoint + $"/characters/{peerRole:D}/conversion";
        var peerPreview = (await other.GetFromJsonAsync<TavernPersonaConversionPreview>(peerPath))!;
        using (var response = await other.PostAsJsonAsync(peerPath, new ConvertTavernCharacterPersona(peerPreview.SettingsVersion, 1, id)))
            Assert.Equal(HttpStatusCode.OK, response.StatusCode); // Same UUID remains private and requires no card-transfer grant.
    }
}
