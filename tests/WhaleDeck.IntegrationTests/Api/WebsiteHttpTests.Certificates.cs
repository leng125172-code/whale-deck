using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using WhaleDeck.Application.Sites;

namespace WhaleDeck.IntegrationTests.Api;

public sealed partial class WebsiteHttpTests
{
    private static object CertificateBody() => new { displayName = "本机测试证书", expectedVersion = 0,
        names = new[] { "certificate.test" }, algorithm = "EcdsaP256", days = 30 };

    [Fact]
    public async Task CertificateHttpReturnsOnlyPublicMetadataAndSeparatesOwners()
    {
        await using var fixture = await Fixture.Start(); using var client = await fixture.Client(); var csrf = await Csrf(client);
        var id = Guid.NewGuid(); var key = Guid.NewGuid(); var path = $"/api/v1/websites/certificates/{id:D}";
        using (var request = Write(client, HttpMethod.Put, path + "/self-signed", csrf, JsonContent.Create(CertificateBody()), key))
        using (var response = await client.SendAsync(request))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var json = await response.Content.ReadAsStringAsync();
            Assert.DoesNotContain("PRIVATE KEY", json); Assert.DoesNotContain("protectedKey", json);
            Assert.Contains("\"trustValidated\":false", json);
            Assert.Contains("no-store", response.Headers.CacheControl!.ToString(), StringComparison.Ordinal);
        }
        Assert.NotNull(fixture.Certificates.LastWrite!.ProtectedKey);
        Assert.Equal("owner", fixture.Certificates.LastWrite.Owner);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/api/v1/websites/certificates/changes/{key:D}")).StatusCode);
        using (var request = Write(client, HttpMethod.Put, path + "/self-signed", csrf, JsonContent.Create(CertificateBody()), key))
        using (var response = await client.SendAsync(request))
        { Assert.Equal(HttpStatusCode.OK, response.StatusCode); Assert.True((await response.Content.ReadFromJsonAsync<WebsiteCertificateResult>())!.Replayed); }
        using var peer = await fixture.Client("peer");
        Assert.Equal(HttpStatusCode.NotFound, (await peer.GetAsync($"/api/v1/websites/certificates/changes/{key:D}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await peer.GetAsync(path)).StatusCode);
        Assert.Empty((await peer.GetFromJsonAsync<WebsiteCertificatePage>("/api/v1/websites/certificates"))!.Items);
        Assert.Single((await client.GetFromJsonAsync<WebsiteCertificatePage>("/api/v1/websites/certificates"))!.Items);
        using (var request = Write(client, HttpMethod.Post, path + "/delete", csrf, JsonContent.Create(new { expectedVersion = 1, confirmed = true })))
        using (var response = await client.SendAsync(request)) Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(path)).StatusCode);
    }

    [Fact]
    public async Task CertificateWritesRequireCurrentLoginAdministratorOriginAndCsrf()
    {
        await using var fixture = await Fixture.Start();
        var path = $"/api/v1/websites/certificates/{Guid.NewGuid():D}/self-signed";
        using var anonymous = await fixture.Client("anonymous"); using var ordinary = await fixture.Client("ordinary", false);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/v1/websites/certificates")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await ordinary.GetAsync("/api/v1/websites/certificates")).StatusCode);
        using var client = await fixture.Client(); var csrf = await Csrf(client);
        using (var request = Write(client, HttpMethod.Put, path, csrf, JsonContent.Create(CertificateBody())))
        { request.Headers.Remove("Origin"); request.Headers.Add("Origin", "https://other.test"); Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(request)).StatusCode); }
        using (var request = Write(client, HttpMethod.Put, path, csrf, JsonContent.Create(CertificateBody())))
        { request.Headers.Remove("X-XSRF-TOKEN"); Assert.Equal(HttpStatusCode.BadRequest, (await client.SendAsync(request)).StatusCode); }
        fixture.Directory.Administrator = false;
        using (var request = Write(client, HttpMethod.Put, path, csrf, JsonContent.Create(CertificateBody())))
            Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(request)).StatusCode);
        Assert.Null(fixture.Certificates.LastWrite);
    }

    [Fact]
    public async Task CertificateJsonAndKeyErrorsNeverReturnThePrivateInput()
    {
        await using var fixture = await Fixture.Start(); using var client = await fixture.Client(); var csrf = await Csrf(client);
        var path = $"/api/v1/websites/certificates/{Guid.NewGuid():D}/import";
        const string secret = "synthetic-private-input-never-echo";
        foreach (var json in new[] { "{\"displayName\":\"one\",\"DisplayName\":\"two\"}", "{\"" + secret + "\":true}",
                     "{\"displayName\":\"one\",\"expectedVersion\":0,\"certificateChainPem\":\"bad\",\"privateKeyPem\":\"" + secret + "\",\"extra\":true}" })
        {
            using var request = Write(client, HttpMethod.Put, path, csrf, new StringContent(json, Encoding.UTF8, "application/json"));
            using var response = await client.SendAsync(request); Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.DoesNotContain(secret, await response.Content.ReadAsStringAsync());
        }
        using (var request = Write(client, HttpMethod.Put, path, csrf, JsonContent.Create(new { displayName = "bad", expectedVersion = 0, certificateChainPem = "bad", privateKeyPem = secret })))
        using (var response = await client.SendAsync(request))
        { Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode); Assert.DoesNotContain(secret, await response.Content.ReadAsStringAsync()); }
        Assert.Null(fixture.Certificates.LastWrite);
    }

    // Recording contract for HTTP transport tests. Actual SQL, encryption and rollback run in NativeWebsiteCertificateTests.
    private sealed class CertificateBackend : IWebsiteCertificateRepository, IWebsiteCertificatePublicReader
    {
        private readonly Dictionary<Guid, (string Owner, WebsiteCertificateSnapshot Snapshot)> records = [];
        private readonly Dictionary<(string Owner, Guid Key), (string Login, string Hash, WebsiteCertificateSnapshot Snapshot)> changes = [];
        private readonly Dictionary<Guid, WebsiteCertificatePublicMaterial> publicRecords = [];
        public Action<int>? AfterPublicRead { get; set; }
        public int PublicReads { get; private set; }
        public WebsiteCertificateWrite? LastWrite { get; private set; }
        public Task<WebsiteCertificatePublicMaterial?> ReadAsync(string owner, Guid id, CancellationToken token)
        {
            token.ThrowIfCancellationRequested(); PublicReads++;
            var result = publicRecords.TryGetValue(id, out var row) && row.Owner == owner ? row : null;
            AfterPublicRead?.Invoke(PublicReads); return Task.FromResult(result);
        }
        public Task<WebsiteCertificateEntry?> FindAsync(string owner, Guid id, CancellationToken token) =>
            Task.FromResult(records.TryGetValue(id, out var row) && row.Owner == owner && row.Snapshot.State == "Active" ? new WebsiteCertificateEntry(row.Snapshot, "stored") : null);
        public Task<WebsiteCertificatePage> ListAsync(string owner, Guid? after, int take, CancellationToken token) =>
            Task.FromResult(new WebsiteCertificatePage(records.Values.Where(row => row.Owner == owner && row.Snapshot.State == "Active")
                .Select(row => new WebsiteCertificateEntry(row.Snapshot, "stored")).ToArray(), null));
        public Task<WebsiteCertificateResult?> ReplayAsync(string owner, string login, Guid key, string hash, CancellationToken token)
        {
            if (!changes.TryGetValue((owner, key), out var row)) return Task.FromResult<WebsiteCertificateResult?>(null);
            if (row.Login != login || row.Hash != hash) throw new InvalidOperationException("WEBSITE_CERTIFICATE_IDEMPOTENCY_CONFLICT");
            return Task.FromResult<WebsiteCertificateResult?>(new(row.Snapshot, true));
        }
        public Task<WebsiteCertificateResult?> FindChangeAsync(string owner, string login, Guid key, CancellationToken token) =>
            Task.FromResult<WebsiteCertificateResult?>(changes.TryGetValue((owner, key), out var row) && row.Login == login ? new(row.Snapshot, true) : null);
        public async Task<WebsiteCertificateResult> WriteAsync(WebsiteCertificateWrite command, Func<CancellationToken, Task> authorize, CancellationToken token)
        {
            await authorize(token);
            var snapshot = command.Action == "Delete" ? records[command.Id].Snapshot with { State = "Deleted", Version = command.ExpectedVersion + 1 }
                : new WebsiteCertificateSnapshot(command.Id, command.DisplayName, command.Origin, "Active", command.ExpectedVersion + 1,
                    JsonSerializer.Deserialize<WebsiteCertificateInformation>(command.InformationJson)!, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
            await authorize(token); LastWrite = command;
            records[command.Id] = (command.Owner, snapshot); changes[(command.Owner, command.Key)] = (command.LoginBinding, command.RequestSha256, snapshot);
            if (command.Action == "Delete") publicRecords.Remove(command.Id);
            else publicRecords[command.Id] = new(command.Owner, command.Id, snapshot.Version, command.CertificateChainPem, command.InformationJson, command.PublicSha256);
            return new(snapshot, false);
        }
    }
}
