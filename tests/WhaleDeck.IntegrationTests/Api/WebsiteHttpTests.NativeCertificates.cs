using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using WhaleDeck.Application.Sites;
using WhaleDeck.Infrastructure.Persistence;

namespace WhaleDeck.IntegrationTests.Api;

public sealed partial class WebsiteHttpTests
{
    // Called by the dedicated non-superuser PostgreSQL fact. The directory remains a controlled identity fixture.
    internal static async Task VerifyNativeCertificateHttpAsync(DbContextOptions<PlatformDbContext> options)
    {
        await using var fixture = await Fixture.Start(certificateDatabase: options);
        using var client = await fixture.Client(); var csrf = await Csrf(client);
        var id = Guid.NewGuid(); var key = Guid.NewGuid(); var path = $"/api/v1/websites/certificates/{id:D}";
        WebsiteCertificateResult first;
        using (var request = Write(client, HttpMethod.Put, path + "/self-signed", csrf, JsonContent.Create(CertificateBody()), key))
        using (var response = await client.SendAsync(request))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            first = (await response.Content.ReadFromJsonAsync<WebsiteCertificateResult>())!;
            Assert.False(first.Replayed); Assert.Equal(1, first.Certificate.Version);
        }
        var read = (await client.GetFromJsonAsync<WebsiteCertificateEntry>(path))!;
        Assert.Equal("stored", read.KeyState); Assert.Equal(first.Certificate.Information.Sha256, read.Certificate.Information.Sha256);
        Assert.False(read.Certificate.Information.TrustValidated);
        using (var request = Write(client, HttpMethod.Put, path + "/self-signed", csrf, JsonContent.Create(CertificateBody()), key))
        using (var response = await client.SendAsync(request))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var replay = (await response.Content.ReadFromJsonAsync<WebsiteCertificateResult>())!;
            Assert.True(replay.Replayed); Assert.Equal(first.Certificate.Information.Sha256, replay.Certificate.Information.Sha256);
        }
        using (var response = await client.GetAsync($"/api/v1/websites/certificates/changes/{key:D}"))
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var peer = await fixture.Client("peer");
        Assert.Equal(HttpStatusCode.NotFound, (await peer.GetAsync(path)).StatusCode);
        await using (var db = new PlatformDbContext(options))
        {
            var stored = await db.WebsiteCertificates.AsNoTracking().SingleAsync(row => row.Id == id);
            Assert.Equal("owner", stored.OwnerSubject); Assert.NotNull(stored.ProtectedKey);
            Assert.Equal(1, await db.WebsiteCertificateChanges.CountAsync(row => row.CertificateId == id));
            Assert.Equal(1, await db.AuditEvents.CountAsync(row => row.TargetId == id.ToString("D")));
        }
        fixture.Directory.Administrator = false;
        using (var request = Write(client, HttpMethod.Post, path + "/delete", csrf, JsonContent.Create(new { expectedVersion = 1, confirmed = true })))
        using (var response = await client.SendAsync(request)) Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        fixture.Directory.Administrator = true;
        using (var request = Write(client, HttpMethod.Post, path + "/delete", csrf, JsonContent.Create(new { expectedVersion = 1, confirmed = true })))
        using (var response = await client.SendAsync(request)) Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(path)).StatusCode);
        await using (var db = new PlatformDbContext(options))
        {
            var deleted = await db.WebsiteCertificates.AsNoTracking().SingleAsync(row => row.Id == id);
            Assert.Equal("Deleted", deleted.State); Assert.Null(deleted.ProtectedKey);
            Assert.Equal(2, await db.WebsiteCertificateChanges.CountAsync(row => row.CertificateId == id));
            var audit = await db.AuditEvents.Where(row => row.TargetId == id.ToString("D")).ToArrayAsync();
            Assert.Equal(2, audit.Length); Assert.DoesNotContain("PRIVATE KEY", JsonSerializer.Serialize(audit));
        }
    }
}
