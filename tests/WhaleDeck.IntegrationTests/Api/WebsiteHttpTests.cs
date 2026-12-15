using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using WhaleDeck.Application.Sites;

namespace WhaleDeck.IntegrationTests.Api;

/// <summary>Actual loopback HTTP/MVC/Cookie/Origin/CSRF. Identity, SQL and Agent are controlled recording contracts.</summary>
public sealed partial class WebsiteHttpTests
{
    private static object DraftBody() => new { displayName = "本机网站", listeners = new[] { new { address = "127.0.0.1", port = 18981 } },
        hostnames = new[] { "site.example" }, isDefault = false, expectedVersion = 0 };

    [Fact]
    public async Task DraftReceiptNeedsExactSaveAndLiveLoginEvenWhenAgentIsDown()
    {
        await using var fixture = await Fixture.Start();
        using var owner = await fixture.Client();
        var key = Guid.NewGuid();
        var site = Guid.NewGuid();
        var path = $"/api/v1/websites/{site:D}/draft/receipt";
        using var write = Write(owner, HttpMethod.Put, $"/api/v1/websites/{site:D}/draft", await Csrf(owner),
            JsonContent.Create(DraftBody()), key);
        using var response = await owner.SendAsync(write);
        response.EnsureSuccessStatusCode();
        var revision = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("revisionId").GetGuid();
        fixture.Backend.Unavailable = true;
        var calls = fixture.Backend.PolicyCalls;
        async Task Check(HttpClient client, HttpStatusCode status, string? url = null, params string[] keys)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url ?? path);
            if (keys.Length > 0) request.Headers.Add("Idempotency-Key", keys);
            using var reply = await client.SendAsync(request);
            Assert.Equal(status, reply.StatusCode);
            if (status != HttpStatusCode.OK) return;
            Assert.True(reply.Headers.CacheControl!.NoStore);
            var json = await reply.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(3, json.EnumerateObject().Count());
            Assert.Equal(site, json.GetProperty("siteId").GetGuid());
            Assert.Equal(1, json.GetProperty("version").GetInt64());
            Assert.Equal(revision, json.GetProperty("revisionId").GetGuid());
        }
        var id = key.ToString("D");
        await Check(owner, HttpStatusCode.OK, path, id);
        await Check(owner, HttpStatusCode.BadRequest);
        await Check(owner, HttpStatusCode.BadRequest, path, id, id);
        await Check(owner, HttpStatusCode.BadRequest, path + "?version=1", id);
        await Check(owner, HttpStatusCode.NotFound, path, Guid.NewGuid().ToString("D"));
        await Check(owner, HttpStatusCode.NotFound, $"/api/v1/websites/{Guid.NewGuid():D}/draft/receipt", id);
        using var peer = await fixture.Client("peer");
        using var otherLogin = await fixture.Client();
        using var denied = await fixture.Client("denied", false);
        await Check(peer, HttpStatusCode.NotFound, path, id);
        await Check(otherLogin, HttpStatusCode.NotFound, path, id);
        await Check(denied, HttpStatusCode.Forbidden, path, id);
        fixture.Backend.DuringReceipt = () => fixture.Directory.Administrator = false;
        await Check(owner, HttpStatusCode.Forbidden, path, id);
        Assert.Equal(1, fixture.Backend.Writes);
        Assert.Equal(calls, fixture.Backend.PolicyCalls);
    }

    [Theory]
    [InlineData("Capabilities", true)]
    [InlineData("GetBinding", true)]
    [InlineData("untrusted-value", false)]
    public async Task RuntimeLogsOnlyKnownPolicyStagesAndKeepsThemOutOfApiResponses(string stage, bool expected)
    {
        await using var fixture = await Fixture.Start();
        using var client = await fixture.Client();
        fixture.Backend.Unavailable = true;
        fixture.Backend.FailedStage = stage;
        using var response = await client.GetAsync("/api/v1/websites/runtime");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain(stage, body, StringComparison.Ordinal);
        var log = Assert.Single(fixture.Warnings.Entries);
        if (expected) Assert.Contains("Websites.Runtime." + stage, log, StringComparison.Ordinal);
        else Assert.DoesNotContain(stage, log, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CookieBoundDraftPlanConfirmResolveAndStatusUseServerRuntimeAndNeverExecute()
    {
        await using var fixture = await Fixture.Start(); using var client = await fixture.Client(); var csrf = await Csrf(client); var site = Guid.NewGuid();
        using (var request = Write(client, HttpMethod.Put, $"/api/v1/websites/{site:D}/draft", csrf, JsonContent.Create(DraftBody())))
        using (var response = await client.SendAsync(request))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Contains("no-store", response.Headers.CacheControl!.ToString(), StringComparison.Ordinal);
        }
        Assert.Equal("owner", fixture.Backend.LastWrite!.ActorSubject);
        Assert.Equal("whaledeck.files.sites", fixture.Backend.LastWrite.ContentRootId);
        Assert.Equal(site, fixture.Backend.LastWrite.Routing.Id);
        using var planRequest = Write(client, HttpMethod.Post, $"/api/v1/websites/{site:D}/publication-plans", csrf,
            JsonContent.Create(new { draftVersion = 1, publishedVersion = 0, hostVersion = 0, action = "Publish" }));
        using var planResponse = await client.SendAsync(planRequest); Assert.Equal(HttpStatusCode.OK, planResponse.StatusCode);
        var plan = (await planResponse.Content.ReadFromJsonAsync<WebsitePublicationPlanView>())!;
        Assert.Equal(0, fixture.Backend.Confirmations);
        Assert.Equal("whaledeck.sites", fixture.Backend.LastPlan!.Runtime.HostResourceId);
        using var confirm = Write(client, HttpMethod.Post, $"/api/v1/websites/publication-plans/{plan.Id:D}/confirm", csrf,
            JsonContent.Create(new { confirmation = plan.Confirmation, confirmed = true }), plan.Id);
        using var accepted = await client.SendAsync(confirm); Assert.Equal(HttpStatusCode.Accepted, accepted.StatusCode);
        var location = accepted.Headers.Location!;
        Assert.Equal($"/api/v1/websites/publications/{plan.Id:D}", location.IsAbsoluteUri ? location.PathAndQuery : location.OriginalString);
        if (location.IsAbsoluteUri) Assert.Equal(client.BaseAddress!.GetLeftPart(UriPartial.Authority), location.GetLeftPart(UriPartial.Authority));
        Assert.Equal("Queued", (await accepted.Content.ReadFromJsonAsync<WebsitePublicationView>())!.State);
        fixture.Backend.Unavailable = true; var calls = fixture.Backend.PolicyCalls;
        using var resolve = Write(client, HttpMethod.Post, $"/api/v1/websites/publication-plans/{plan.Id:D}/resolve", csrf,
            JsonContent.Create(new { confirmation = plan.Confirmation }), plan.Id);
        using var resolved = await client.SendAsync(resolve); Assert.Equal(HttpStatusCode.OK, resolved.StatusCode);
        Assert.Equal("Registered", (await resolved.Content.ReadFromJsonAsync<WebsitePublicationRegistrationView>())!.State);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/api/v1/websites/{site:D}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/api/v1/websites/publications/{plan.Id:D}")).StatusCode);
        Assert.Equal(calls, fixture.Backend.PolicyCalls);
        Assert.Equal(1, fixture.Backend.Confirmations); Assert.Equal(1, fixture.Backend.Resolutions);
    }

    [Theory]
    [InlineData("anonymous", false, HttpStatusCode.Unauthorized)]
    [InlineData("ordinary", false, HttpStatusCode.Forbidden)]
    [InlineData("forged-admin", true, HttpStatusCode.Forbidden)]
    public async Task AnonymousOrdinaryAndForgedAdministrativeClaimsCannotReachPolicyOrMetadata(string subject, bool administrator, HttpStatusCode expected)
    {
        await using var fixture = await Fixture.Start(); using var client = await fixture.Client(subject, administrator); var csrf = await Csrf(client);
        using var read = await client.GetAsync("/api/v1/websites/runtime"); Assert.Equal(expected, read.StatusCode);
        using var request = Write(client, HttpMethod.Put, $"/api/v1/websites/{Guid.NewGuid():D}/draft", csrf, JsonContent.Create(DraftBody()));
        using var write = await client.SendAsync(request); Assert.Equal(expected, write.StatusCode);
        Assert.Equal(0, fixture.Backend.PolicyCalls); Assert.Equal(0, fixture.Backend.Writes);
    }

    [Theory]
    [InlineData("csrf")][InlineData("origin")][InlineData("missing-origin")][InlineData("key")][InlineData("duplicate-key")]
    public async Task OriginCsrfAndCanonicalUniqueKeysAreRequiredBeforePolicy(string variant)
    {
        await using var fixture = await Fixture.Start(); using var client = await fixture.Client(); var csrf = await Csrf(client);
        using var request = Write(client, HttpMethod.Put, $"/api/v1/websites/{Guid.NewGuid():D}/draft", csrf, JsonContent.Create(DraftBody()));
        if (variant == "csrf") request.Headers.Remove("X-XSRF-TOKEN");
        if (variant is "origin" or "missing-origin") request.Headers.Remove("Origin");
        if (variant == "origin") request.Headers.Add("Origin", "http://unapproved.invalid");
        if (variant == "key") { request.Headers.Remove("Idempotency-Key"); request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString("N")); }
        if (variant == "duplicate-key") request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString("D"));
        using var response = await client.SendAsync(request);
        Assert.Contains(response.StatusCode, new[] { HttpStatusCode.BadRequest, HttpStatusCode.Forbidden });
        Assert.Equal(0, fixture.Backend.PolicyCalls); Assert.Equal(0, fixture.Backend.Writes);
    }

    [Theory]
    [InlineData("duplicate")][InlineData("case-duplicate")][InlineData("nested-duplicate")][InlineData("unknown-root")]
    [InlineData("unknown-listener")][InlineData("missing")][InlineData("null-listener")][InlineData("depth")][InlineData("budget")]
    public async Task AmbiguousUnknownAndOverBudgetJsonCannotSmugglePolicyOrActor(string variant)
    {
        await using var fixture = await Fixture.Start(); using var client = await fixture.Client(); var csrf = await Csrf(client);
        var body = JsonSerializer.Serialize(DraftBody());
        body = variant switch
        {
            "duplicate" => body[..^1] + ",\"displayName\":\"other\"}",
            "case-duplicate" => body[..^1] + ",\"DisplayName\":\"other\"}",
            "nested-duplicate" => body.Replace("\"port\":18981", "\"port\":18981,\"PORT\":18982", StringComparison.Ordinal),
            "unknown-root" => body[..^1] + ",\"runtimeUser\":\"0:0\",\"actorSubject\":\"peer\"}",
            "unknown-listener" => body.Replace("\"port\":18981", "\"port\":18981,\"path\":\"/private-marker\"", StringComparison.Ordinal),
            "missing" => "{}",
            "null-listener" => body.Replace("{\"address\":\"127.0.0.1\",\"port\":18981}", "null", StringComparison.Ordinal),
            "depth" => "{\"extra\":" + new string('[', 10) + "0" + new string(']', 10) + "}",
            "budget" => "{\"displayName\":\"" + new string('a', 70000) + "\"}",
            _ => throw new ArgumentException("Unknown HTTP fixture variant.", nameof(variant))
        };
        using var request = Write(client, HttpMethod.Put, $"/api/v1/websites/{Guid.NewGuid():D}/draft", csrf, new StringContent(body, Encoding.UTF8, "application/json"));
        using var response = await client.SendAsync(request);
        Assert.Equal(variant == "budget" ? HttpStatusCode.RequestEntityTooLarge : HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(0, fixture.Backend.PolicyCalls); Assert.Equal(0, fixture.Backend.Writes);
    }

    [Theory]
    [InlineData("directory")][InlineData("logout-during-policy")][InlineData("directory-during-write")]
    public async Task CurrentDirectoryAndLiveSessionAreRecheckedAroundDependencies(string variant)
    {
        await using var fixture = await Fixture.Start(); using var client = await fixture.Client(); var csrf = await Csrf(client);
        if (variant == "directory") fixture.Directory.Administrator = false;
        if (variant == "logout-during-policy") fixture.Backend.DuringPolicy = fixture.Logout;
        if (variant == "directory-during-write") fixture.Backend.DuringWrite = () => { fixture.Directory.Administrator = false; return Task.CompletedTask; };
        using var request = Write(client, HttpMethod.Put, $"/api/v1/websites/{Guid.NewGuid():D}/draft", csrf, JsonContent.Create(DraftBody()));
        using var response = await client.SendAsync(request); Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(0, fixture.Backend.Writes);
    }

    [Fact]
    public async Task EntireSupportedInternationalHostnameSetFitsTheBoundedHttpInput()
    {
        await using var fixture = await Fixture.Start(); using var client = await fixture.Client(); var csrf = await Csrf(client);
        var label = new string('例', 45);
        var names = Enumerable.Range(0, 32).Select(index => $"n{index}.{label}.{label}.{label}.example").ToArray();
        var body = JsonSerializer.Serialize(new { displayName = "国际化域名", listeners = new[] { new { address = "127.0.0.1", port = 18981 } },
            hostnames = names, isDefault = false, expectedVersion = 0 });
        Assert.InRange(Encoding.UTF8.GetByteCount(body), 16385, 65536);
        using var request = Write(client, HttpMethod.Put, $"/api/v1/websites/{Guid.NewGuid():D}/draft", csrf, new StringContent(body, Encoding.UTF8, "application/json"));
        using var response = await client.SendAsync(request); Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(32, fixture.Backend.LastWrite!.Routing.Hostnames.Count);
        Assert.All(fixture.Backend.LastWrite.Routing.Hostnames, name => Assert.True(name.All(char.IsAscii)));
    }

    [Fact]
    public async Task DisabledAndUnavailableRuntimeNeverInventReadinessOrLeakAgentDetails()
    {
        await using (var disabled = await Fixture.Start(false))
        {
            using var client = await disabled.Client(); var view = await client.GetFromJsonAsync<WebsiteRuntimeView>("/api/v1/websites/runtime");
            Assert.False(view!.Enabled); Assert.Empty(view.Allocation); Assert.Equal(0, disabled.Backend.PolicyCalls);
            using var list = await client.GetAsync("/api/v1/websites"); Assert.Equal(HttpStatusCode.OK, list.StatusCode);
            var csrf = await Csrf(client);
            using var write = Write(client, HttpMethod.Put, $"/api/v1/websites/{Guid.NewGuid():D}/draft", csrf, JsonContent.Create(DraftBody()));
            using var rejected = await client.SendAsync(write); Assert.Equal(HttpStatusCode.ServiceUnavailable, rejected.StatusCode);
            Assert.Equal(0, disabled.Backend.PolicyCalls); Assert.Equal(0, disabled.Backend.Writes);
        }
        await using var unavailable = await Fixture.Start(); using var active = await unavailable.Client(); unavailable.Backend.Unavailable = true;
        using var response = await active.GetAsync("/api/v1/websites/runtime"); Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync(); Assert.Contains("WEBSITE_RUNTIME_UNAVAILABLE", body, StringComparison.Ordinal);
        Assert.DoesNotContain("private-agent-detail", body, StringComparison.Ordinal);
        using var problem = JsonDocument.Parse(body);
        var trace = problem.RootElement.GetProperty("traceId").GetString();
        Assert.False(string.IsNullOrWhiteSpace(trace));
        var log = Assert.Single(unavailable.Warnings.Entries);
        Assert.Contains("Websites.Runtime", log, StringComparison.Ordinal);
        Assert.Contains("Unavailable", log, StringComparison.Ordinal);
        Assert.Contains(trace, log, StringComparison.Ordinal);
        Assert.DoesNotContain("private-agent-detail", log, StringComparison.Ordinal);
        Assert.DoesNotContain("StatusCode", body, StringComparison.Ordinal);
        unavailable.Backend.Unavailable = false;
        using var recovered = await active.GetAsync("/api/v1/websites/runtime");
        Assert.Equal(HttpStatusCode.OK, recovered.StatusCode);
        Assert.Single(unavailable.Warnings.Entries);
    }

    [Theory]
    [InlineData("other-login")][InlineData("other-subject")][InlineData("wrong-route")][InlineData("corrupt")][InlineData("not-confirmed")]
    public async Task ApprovalRequiresItsOriginalLoginMatchingPlanIdAndExplicitConfirmation(string variant)
    {
        await using var fixture = await Fixture.Start(); using var owner = await fixture.Client(); var csrf = await Csrf(owner); var site = Guid.NewGuid();
        using (var write = Write(owner, HttpMethod.Put, $"/api/v1/websites/{site:D}/draft", csrf, JsonContent.Create(DraftBody())))
        using (var response = await owner.SendAsync(write)) Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var prepare = Write(owner, HttpMethod.Post, $"/api/v1/websites/{site:D}/publication-plans", csrf,
            JsonContent.Create(new { draftVersion = 1, publishedVersion = 0, hostVersion = 0, action = "Publish" }));
        using var prepared = await owner.SendAsync(prepare); Assert.Equal(HttpStatusCode.OK, prepared.StatusCode);
        var plan = (await prepared.Content.ReadFromJsonAsync<WebsitePublicationPlanView>())!;
        var calls = fixture.Backend.PolicyCalls;
        using var caller = await fixture.Client(variant == "other-subject" ? "peer" : "owner");
        // The final three variants use the original login; the first two test real distinct opaque references.
        var client = variant is "other-login" or "other-subject" ? caller : owner;
        var token = client == owner ? csrf : await Csrf(client);
        var id = variant == "wrong-route" ? Guid.NewGuid() : plan.Id;
        var confirmation = variant == "corrupt" ? (plan.Confirmation[0] == 'A' ? "B" : "A") + plan.Confirmation[1..] : plan.Confirmation;
        using var request = Write(client, HttpMethod.Post, $"/api/v1/websites/publication-plans/{id:D}/confirm", token,
            JsonContent.Create(new { confirmation, confirmed = variant != "not-confirmed" }), id);
        using var rejected = await client.SendAsync(request);
        Assert.Equal(variant is "other-login" or "other-subject" ? HttpStatusCode.Forbidden : HttpStatusCode.BadRequest, rejected.StatusCode);
        Assert.Equal(calls, fixture.Backend.PolicyCalls); Assert.Equal(0, fixture.Backend.Confirmations);
    }
}
