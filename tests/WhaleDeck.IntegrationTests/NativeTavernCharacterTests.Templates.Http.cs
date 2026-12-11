using System.Net;
using System.Net.Http.Json;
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
    }
}
