using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using WhaleDeck.Application.Services;

namespace WhaleDeck.IntegrationTests;

public sealed partial class NativeTavernCharacterTests
{
    private static async Task VerifyTemplates(HttpClient owner, HttpClient second, HttpClient other,
        HttpClient anonymous, HttpClient denied, Directory directory)
    {
        const string path = "/api/v1/tavern/templates";
        using (var response = await anonymous.GetAsync(path)) Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        using (var response = await denied.GetAsync(path)) Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(0, (await owner.GetFromJsonAsync<TavernTemplateSettings>(path))!.Version);
        var command = new SaveTavernTemplateSettings(0, new() { Context = new() { StoryString = "PRIVATE_HTTP_TEMPLATE {{description}}" } });
        using (var request = new HttpRequestMessage(HttpMethod.Put, path) { Content = JsonContent.Create(command) })
        {
            request.Headers.Add("Origin", "http://other.example");
            using var response = await owner.SendAsync(request); Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }
        var csrf = owner.DefaultRequestHeaders.GetValues(CsrfHeader).Single(); owner.DefaultRequestHeaders.Remove(CsrfHeader);
        try { using var response = await owner.PutAsJsonAsync(path, command); Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode); }
        finally { owner.DefaultRequestHeaders.Add(CsrfHeader, csrf); }
        using (var response = await owner.PutAsJsonAsync(path, command with { Draft = new() { Context = new() { StoryString = "{{#if description}}" } } }))
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using (var response = await owner.PutAsJsonAsync(path, command with { Draft = new() { ContextPresetId = Guid.NewGuid() } }))
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using (var response = await owner.PutAsJsonAsync(path, command with { Draft = new() { Instruct = new() { InputSequence = "NUL\0" } } }))
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using (var response = await owner.PutAsJsonAsync(path, command))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Contains("no-store", response.Headers.CacheControl!.ToString(), StringComparison.Ordinal);
        }
        Assert.Equal(command.Draft!.Context, (await second.GetFromJsonAsync<TavernTemplateSettings>(path))!.Draft.Context);
        Assert.Equal(0, (await other.GetFromJsonAsync<TavernTemplateSettings>(path))!.Version);
        using (var response = await second.PutAsJsonAsync(path, command)) Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var writes = await Task.WhenAll(owner.PutAsJsonAsync(path, command with { ExpectedVersion = 1 }), second.PutAsJsonAsync(path, command with { ExpectedVersion = 1 }));
        try
        {
            Assert.Single(writes, response => response.StatusCode == HttpStatusCode.OK);
            Assert.Single(writes, response => response.StatusCode == HttpStatusCode.Conflict);
        }
        finally { foreach (var response in writes) response.Dispose(); }
        directory.RevokedSubject = "tavern-http-owner";
        try
        {
            using (var response = await owner.GetAsync(path)) Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            using (var response = await second.PutAsJsonAsync(path, command with { ExpectedVersion = 2 })) Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }
        finally { directory.RevokedSubject = null; }
        Assert.Equal(2, (await second.GetFromJsonAsync<TavernTemplateSettings>(path))!.Version);
        var presetId = Guid.NewGuid(); var transfer = path + $"/presets/context/{presetId:D}";
        const string portable = """{"name":"HTTP portable","story_string":"{{description}}","story_string_position":0,"vendor":{"retained":true}}""";
        StringContent File() => new(portable, Encoding.UTF8, "application/json");
        using (var response = await anonymous.PostAsync(transfer + "/import?expectedVersion=2", File())) Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        foreach (var (client, status) in new[] { (anonymous, HttpStatusCode.Unauthorized), (denied, HttpStatusCode.Forbidden) })
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, transfer + "/import?expectedVersion=2") { Content = File() };
            request.Headers.Add("Origin", owner.BaseAddress!.GetLeftPart(UriPartial.Authority));
            if (ReferenceEquals(client, denied))
            {
                var deniedCsrf = (await denied.GetFromJsonAsync<CsrfToken>("/test/csrf"))!;
                request.Headers.Add(CsrfHeader, deniedCsrf.Token);
            }
            using var response = await client.SendAsync(request); Assert.Equal(status, response.StatusCode);
        }
        using (var request = new HttpRequestMessage(HttpMethod.Post, transfer + "/import?expectedVersion=2") { Content = File() })
        {
            request.Headers.Add("Origin", "http://other.example");
            using var response = await owner.SendAsync(request); Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }
        owner.DefaultRequestHeaders.Remove(CsrfHeader);
        try { using var response = await owner.PostAsync(transfer + "/import?expectedVersion=2", File()); Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode); }
        finally { owner.DefaultRequestHeaders.Add(CsrfHeader, csrf); }
        using (var response = await owner.PostAsync(transfer + "/import?expectedVersion=2", File())) Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using (var response = await second.GetAsync(transfer + "/export?expectedVersion=3"))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode); Assert.Contains("no-store", response.Headers.CacheControl!.ToString(), StringComparison.Ordinal);
            using var document = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync());
            Assert.True(document.RootElement.GetProperty("vendor").GetProperty("retained").GetBoolean());
        }
        using (var response = await other.GetAsync(transfer + "/export?expectedVersion=0")) Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        using (var response = await owner.GetAsync(transfer + "/export?expectedVersion=2")) Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        using (var response = await second.PostAsync(transfer + "/import?expectedVersion=3", File())) Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        using (var response = await second.PostAsync(transfer + "/import?expectedVersion=3&replace=true", File())) Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        await VerifyBuiltinTemplateCatalog(owner, second, other, anonymous, denied, directory);
    }

    private static async Task VerifyBuiltinTemplateCatalog(HttpClient owner, HttpClient second, HttpClient other,
        HttpClient anonymous, HttpClient denied, Directory directory)
    {
        const string path = "/api/v1/tavern/templates/catalog";
        using (var response = await anonymous.GetAsync(path)) Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        using (var response = await denied.GetAsync(path)) Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        using var read = await owner.GetAsync(path); Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        Assert.Contains("no-store", read.Headers.CacheControl!.ToString(), StringComparison.Ordinal);
        var catalog = (await read.Content.ReadFromJsonAsync<TavernTemplateCatalog>())!;
        Assert.Equal(85, catalog.Entries.Length);
        var entry = catalog.Entries.Single(item => item.Kind == "instruct" && item.Name == "ChatML");
        var import = path + $"/{entry.Id:D}/import?expectedVersion=4";
        using (var request = new HttpRequestMessage(HttpMethod.Post, import))
        {
            request.Headers.Add("Origin", "http://other.example");
            using var response = await owner.SendAsync(request); Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }
        var csrf = owner.DefaultRequestHeaders.GetValues(CsrfHeader).Single(); owner.DefaultRequestHeaders.Remove(CsrfHeader);
        try { using var response = await owner.PostAsync(import, null); Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode); }
        finally { owner.DefaultRequestHeaders.Add(CsrfHeader, csrf); }
        using (var response = await owner.PostAsync(import, null)) Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var saved = (await second.GetFromJsonAsync<TavernTemplateSettings>("/api/v1/tavern/templates"))!;
        Assert.Equal(5, saved.Version); Assert.Null(saved.Draft.InstructPresetId); Assert.False(saved.Draft.Instruct.Enabled);
        Assert.Equal(entry.Id, Assert.Single(saved.Draft.InstructPresets).Id);
        Assert.Empty((await other.GetFromJsonAsync<TavernTemplateSettings>("/api/v1/tavern/templates"))!.Draft.InstructPresets);
        using (var response = await second.PostAsync(import, null)) Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        directory.RevokedSubject = "tavern-http-owner";
        try
        {
            using (var response = await owner.GetAsync(path)) Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            using (var response = await owner.PostAsync(import, null)) Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }
        finally { directory.RevokedSubject = null; }
        Assert.Equal(5, (await second.GetFromJsonAsync<TavernTemplateSettings>("/api/v1/tavern/templates"))!.Version);
        var system = catalog.Entries.Single(item => item.Kind == "sysprompt" && item.Name == "Actor");
        var systemImport = path + $"/{system.Id:D}/import?expectedVersion=5";
        using (var response = await owner.PostAsync(systemImport, null)) Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var systemSaved = (await second.GetFromJsonAsync<TavernTemplateSettings>("/api/v1/tavern/templates"))!;
        Assert.Equal(6, systemSaved.Version); Assert.False(systemSaved.Draft.SystemPromptEnabled);
        Assert.Null(systemSaved.Draft.SystemPromptPresetId); Assert.Equal("", systemSaved.Draft.SystemPrompt.Content);
        Assert.Equal(system.Id, Assert.Single(systemSaved.Draft.SystemPromptPresets).Id);
        using (var response = await owner.GetAsync($"/api/v1/tavern/templates/presets/sysprompt/{system.Id:D}/export?expectedVersion=6"))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            using var document = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync());
            Assert.Equal("Actor", document.RootElement.GetProperty("name").GetString());
            Assert.NotEmpty(document.RootElement.GetProperty("content").GetString()!);
        }
        using (var response = await other.GetAsync($"/api/v1/tavern/templates/presets/sysprompt/{system.Id:D}/export?expectedVersion=0"))
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        await VerifyLegacySystemPromptMigration(owner, second, other, anonymous, denied, directory);
    }

    private static async Task VerifyLegacySystemPromptMigration(HttpClient owner, HttpClient second, HttpClient other,
        HttpClient anonymous, HttpClient denied, Directory directory)
    {
        const string path = "/api/v1/tavern/templates";
        var source = Guid.NewGuid(); var id = Guid.NewGuid();
        const string legacy = """{"name":"Legacy HTTP","input_sequence":"I","system_prompt":"LEGACY_HTTP_PRIVATE {{char}}","vendor":{"retained":true}}""";
        using (var response = await owner.PostAsync($"{path}/presets/instruct/{source:D}/import?expectedVersion=6",
            new StringContent(legacy, Encoding.UTF8, "application/json"))) Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var before = (await second.GetFromJsonAsync<TavernTemplateSettings>(path))!;
        var command = new MigrateTavernInstructSystemPrompt(7, id, "Migrated HTTP");
        var migration = $"{path}/presets/instruct/{source:D}/migrate-system-prompt";
        foreach (var client in new[] { anonymous, denied })
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, migration) { Content = JsonContent.Create(command) };
            request.Headers.Add("Origin", owner.BaseAddress!.GetLeftPart(UriPartial.Authority));
            if (ReferenceEquals(client, denied)) request.Headers.Add(CsrfHeader, (await denied.GetFromJsonAsync<CsrfToken>("/test/csrf"))!.Token);
            using var response = await client.SendAsync(request);
            Assert.Equal(ReferenceEquals(client, anonymous) ? HttpStatusCode.Unauthorized : HttpStatusCode.Forbidden, response.StatusCode);
        }
        using (var request = new HttpRequestMessage(HttpMethod.Post, migration) { Content = JsonContent.Create(command) })
        {
            request.Headers.Add("Origin", "http://other.example");
            using var response = await owner.SendAsync(request); Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }
        var csrf = owner.DefaultRequestHeaders.GetValues(CsrfHeader).Single(); owner.DefaultRequestHeaders.Remove(CsrfHeader);
        try { using var response = await owner.PostAsJsonAsync(migration, command); Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode); }
        finally { owner.DefaultRequestHeaders.Add(CsrfHeader, csrf); }
        using (var request = new HttpRequestMessage(HttpMethod.Post, migration) { Content = JsonContent.Create(command with { ExpectedVersion = 0 }) })
        {
            request.Headers.Add("Origin", other.BaseAddress!.GetLeftPart(UriPartial.Authority));
            request.Headers.Add(CsrfHeader, (await other.GetFromJsonAsync<CsrfToken>("/test/csrf"))!.Token);
            using var response = await other.SendAsync(request);
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.DoesNotContain("LEGACY_HTTP_PRIVATE", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }
        using (var response = await owner.PostAsJsonAsync(migration, command))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Contains("no-store", response.Headers.CacheControl!.ToString(), StringComparison.Ordinal);
        }
        var saved = (await second.GetFromJsonAsync<TavernTemplateSettings>(path))!; Assert.Equal(8, saved.Version);
        Assert.Equal(JsonSerializer.Serialize(before.Draft), JsonSerializer.Serialize(saved.Draft with { SystemPromptPresets = before.Draft.SystemPromptPresets }));
        Assert.Equal("LEGACY_HTTP_PRIVATE {{char}}", saved.Draft.SystemPromptPresets.Single(item => item.Id == id).Definition.Content);
        Assert.Equal(legacy, saved.Draft.InstructPresets.Single(item => item.Id == source).Source);
        using (var response = await second.PostAsJsonAsync(migration, command)) Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        directory.RevokedSubject = "tavern-http-owner";
        try { using var response = await owner.PostAsJsonAsync(migration, command with { ExpectedVersion = 8, Id = Guid.NewGuid() }); Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode); }
        finally { directory.RevokedSubject = null; }
        Assert.Equal(8, (await second.GetFromJsonAsync<TavernTemplateSettings>(path))!.Version);
    }
}
