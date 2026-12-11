using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using WhaleDeck.Application.Services;

namespace WhaleDeck.IntegrationTests;

public sealed partial class NativeTavernCharacterTests
{
    private static async Task VerifyAiProviderRegistry(HttpClient owner, HttpClient second, HttpClient ordinary,
        HttpClient peer, HttpClient anonymous, HttpClient denied, Directory directory)
    {
        const string path = "/api/v1/ai/providers";
        using (var response = await anonymous.GetAsync(path)) Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        foreach (var client in new[] { ordinary, denied })
        { using var response = await client.GetAsync(path); Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode); }
        var command = AiProviderRegistryTests.Graph();
        using (var request = new HttpRequestMessage(HttpMethod.Put, path) { Content = JsonContent.Create(command) })
        {
            request.Headers.Add("Origin", "http://foreign.example");
            using var response = await owner.SendAsync(request); Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }
        var csrf = owner.DefaultRequestHeaders.GetValues(CsrfHeader).Single(); owner.DefaultRequestHeaders.Remove(CsrfHeader);
        try { using var response = await owner.PutAsJsonAsync(path, command); Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode); }
        finally { owner.DefaultRequestHeaders.Add(CsrfHeader, csrf); }
        using (var response = await owner.PutAsJsonAsync(path, command))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode); Assert.Contains("no-store", response.Headers.CacheControl!.ToString(), StringComparison.Ordinal);
        }
        var saved = (await second.GetFromJsonAsync<AiProviderRegistry>(path))!;
        Assert.Equal(1, saved.Version); Assert.Equal("manual", saved.Models[0].Source); Assert.Equal("unknown", saved.Models[0].VerificationState);
        var connection = saved.Connections[0].Definition.Id;
        var credentialPath = path + $"/connections/{connection:D}/credential";
        const string canary = "SYNTHETIC_HTTP_AI_SECRET_CANARY";
        using (var response = await owner.PutAsJsonAsync(credentialPath, new ChangeAiCredential(1, false, new(canary, []))))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.DoesNotContain(canary, await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }
        saved = (await second.GetFromJsonAsync<AiProviderRegistry>(path))!;
        Assert.Equal(2, saved.Version); Assert.Equal("configured", saved.Connections[0].CredentialState);
        using (var response = await owner.PutAsJsonAsync(credentialPath, new ChangeAiCredential(2, false, new(null, [new("Host", canary)]))))
        {
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.DoesNotContain(canary, await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }
        using (var response = await owner.PutAsJsonAsync(path, command)) Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        using (var response = await owner.PutAsJsonAsync(path, new SaveAiProviderRegistry(2, [], [], [], [], [], []))) Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var forged = JsonSerializer.Serialize(command with { ExpectedVersion = 2 }).Replace("\"WireModelId\"", "\"VerificationState\":\"verified\",\"WireModelId\"", StringComparison.Ordinal);
        using (var response = await owner.PutAsync(path, new StringContent(forged, Encoding.UTF8, "application/json")))
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var peerCsrf = (await peer.GetFromJsonAsync<CsrfToken>("/test/csrf"))!.Token;
        using (var request = new HttpRequestMessage(HttpMethod.Put, path) { Content = JsonContent.Create(AiProviderRegistryTests.Graph()) })
        {
            request.Headers.Add("Origin", peer.BaseAddress!.GetLeftPart(UriPartial.Authority)); request.Headers.Add(CsrfHeader, peerCsrf);
            using var response = await peer.SendAsync(request); Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }
        using (var request = new HttpRequestMessage(HttpMethod.Put, credentialPath) { Content = JsonContent.Create(new ChangeAiCredential(1, false, new(canary, []))) })
        {
            request.Headers.Add("Origin", peer.BaseAddress!.GetLeftPart(UriPartial.Authority)); request.Headers.Add(CsrfHeader, peerCsrf);
            using var response = await peer.SendAsync(request); Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }
        directory.RevokedSubject = "tavern-http-owner";
        try { using var response = await owner.PutAsJsonAsync(credentialPath, new ChangeAiCredential(2, true, null)); Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode); }
        finally { directory.RevokedSubject = null; }
        saved = (await second.GetFromJsonAsync<AiProviderRegistry>(path))!;
        Assert.Equal(2, saved.Version); Assert.Equal("configured", saved.Connections[0].CredentialState);
    }
}
