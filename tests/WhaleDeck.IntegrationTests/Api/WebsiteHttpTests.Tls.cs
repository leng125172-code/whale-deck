using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using WhaleDeck.Application.Sites;

namespace WhaleDeck.IntegrationTests.Api;

public sealed partial class WebsiteHttpTests
{
    private static string TlsBody(string? extra = null) => JsonSerializer.Serialize(DraftBody())[..^1] +
        ",\"tls\":{\"certificateId\":\"22222222-2222-4222-8222-222222222222\",\"certificateVersion\":3," +
        "\"listeners\":[{\"address\":\"127.0.0.1\",\"port\":18981}]" + extra + "}}";

    [Fact]
    public async Task TlsDraftAndApprovalExposeOnlyTheServerBoundPublicRevision()
    {
        await using var fixture = await Fixture.Start(); fixture.Backend.SupportsTls = true;
        using var client = await fixture.Client(); var csrf = await Csrf(client); var site = Guid.NewGuid();
        var runtime = (await client.GetFromJsonAsync<WebsiteRuntimeView>("/api/v1/websites/runtime"))!; Assert.True(runtime.SupportsTls);
        using var write = Write(client, HttpMethod.Put, $"/api/v1/websites/{site:D}/draft", csrf, new StringContent(TlsBody(), Encoding.UTF8, "application/json"));
        using var response = await client.SendAsync(write); Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(3, fixture.Backend.LastWrite!.Tls!.CertificateVersion);
        using var request = Write(client, HttpMethod.Post, $"/api/v1/websites/{site:D}/publication-plans", csrf,
            JsonContent.Create(new { draftVersion = 1, publishedVersion = 0, hostVersion = 0, action = "Publish" }));
        using var prepared = await client.SendAsync(request); Assert.Equal(HttpStatusCode.OK, prepared.StatusCode);
        var text = await prepared.Content.ReadAsStringAsync(); var plan = (await prepared.Content.ReadFromJsonAsync<WebsitePublicationPlanView>())!;
        Assert.NotNull(plan.Tls); Assert.Equal(fixture.Backend.Draft!.Tls!.CertificateId, plan.Tls.CertificateId);
        Assert.Equal(fixture.Backend.Draft.Tls.Listeners.ToArray(), plan.Tls.Listeners.ToArray());
        Assert.Equal(3, plan.Tls.CertificateVersion); Assert.Equal(new string('d', 64), plan.Tls.PublicSha256);
        using var json = JsonDocument.Parse(text);
        AssertNoCertificateSecrets(json.RootElement);
        Assert.Equal(0, fixture.Backend.Confirmations);
    }

    [Theory]
    [InlineData("privateKeyPem")][InlineData("certificateChainPem")][InlineData("publicSha256")]
    [InlineData("actorSubject")][InlineData("runtimeInstanceId")][InlineData("certificateVersion")]
    public async Task TlsInputCannotSupplySecretsOrServerFactsOrDuplicateFields(string field)
    {
        await using var fixture = await Fixture.Start(); fixture.Backend.SupportsTls = true;
        using var client = await fixture.Client(); var csrf = await Csrf(client);
        using var write = Write(client, HttpMethod.Put, $"/api/v1/websites/{Guid.NewGuid():D}/draft", csrf,
            new StringContent(TlsBody(",\"" + field + "\":\"unapproved\""), Encoding.UTF8, "application/json"));
        using var response = await client.SendAsync(write); Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(0, fixture.Backend.PolicyCalls); Assert.Equal(0, fixture.Backend.Writes);
    }

    [Theory]
    [InlineData("null-listeners")][InlineData("null-listener")][InlineData("empty-listeners")]
    [InlineData("version")][InlineData("outside-routing")][InlineData("no-hostnames")]
    public async Task TlsSelectionMustHaveARevisionNamesAndAnAllocatedRoutingListener(string variant)
    {
        await using var fixture = await Fixture.Start(); fixture.Backend.SupportsTls = true;
        using var client = await fixture.Client(); var csrf = await Csrf(client); var text = TlsBody();
        text = variant switch
        {
            "null-listeners" => text.Replace("\"listeners\":[{\"address\":\"127.0.0.1\",\"port\":18981}]}}", "\"listeners\":null}}", StringComparison.Ordinal),
            "null-listener" => text.Replace("\"listeners\":[{\"address\":\"127.0.0.1\",\"port\":18981}]}}", "\"listeners\":[null]}}", StringComparison.Ordinal),
            "empty-listeners" => text.Replace("\"listeners\":[{\"address\":\"127.0.0.1\",\"port\":18981}]}}", "\"listeners\":[]}}", StringComparison.Ordinal),
            "version" => text.Replace("\"certificateVersion\":3", "\"certificateVersion\":0", StringComparison.Ordinal),
            "outside-routing" => text.Replace("\"port\":18981}]}}", "\"port\":18982}]}}", StringComparison.Ordinal),
            "no-hostnames" => text.Replace("\"hostnames\":[\"site.example\"]", "\"hostnames\":[]", StringComparison.Ordinal),
            _ => throw new ArgumentException("Unknown TLS HTTP fixture variant.", nameof(variant))
        };
        using var write = Write(client, HttpMethod.Put, $"/api/v1/websites/{Guid.NewGuid():D}/draft", csrf, new StringContent(text, Encoding.UTF8, "application/json"));
        using var response = await client.SendAsync(write); Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode); Assert.Equal(0, fixture.Backend.Writes);
    }

    [Fact]
    public async Task AgentWithoutTlsCapabilityCannotSaveATlsDraftAndHttpStillWorks()
    {
        await using var fixture = await Fixture.Start(); using var client = await fixture.Client(); var csrf = await Csrf(client);
        Assert.False((await client.GetFromJsonAsync<WebsiteRuntimeView>("/api/v1/websites/runtime"))!.SupportsTls);
        using var tls = Write(client, HttpMethod.Put, $"/api/v1/websites/{Guid.NewGuid():D}/draft", csrf,
            new StringContent(TlsBody(), Encoding.UTF8, "application/json"));
        using var refused = await client.SendAsync(tls); Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode); Assert.Equal(0, fixture.Backend.Writes);
        using var http = Write(client, HttpMethod.Put, $"/api/v1/websites/{Guid.NewGuid():D}/draft", csrf, JsonContent.Create(DraftBody()));
        using var saved = await client.SendAsync(http); Assert.Equal(HttpStatusCode.OK, saved.StatusCode); Assert.Equal(1, fixture.Backend.Writes);
    }

    private static void AssertNoCertificateSecrets(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in value.EnumerateObject())
            {
                Assert.DoesNotContain("pem", property.Name, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("ciphertext", property.Name, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("privateKey", property.Name, StringComparison.OrdinalIgnoreCase);
                AssertNoCertificateSecrets(property.Value);
            }
        }
        else if (value.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in value.EnumerateArray()) AssertNoCertificateSecrets(item);
        }
        else if (value.ValueKind == JsonValueKind.String)
        {
            // Opaque signatures may contain "pem" by chance; actual PEM must never be returned.
            Assert.DoesNotContain("-----BEGIN ", value.GetString()!, StringComparison.Ordinal);
        }
    }
}
