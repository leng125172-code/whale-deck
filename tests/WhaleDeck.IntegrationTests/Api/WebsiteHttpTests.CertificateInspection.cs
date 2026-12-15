using System.Net;
using System.Net.Http.Json;
using WhaleDeck.Application.Sites;

namespace WhaleDeck.IntegrationTests.Api;

public sealed partial class WebsiteHttpTests
{
    [Fact]
    public async Task CertificateInspectionHttpIsOwnerScopedVersionBoundPublicAndUncached()
    {
        await using var fixture = await Fixture.Start(); using var client = await fixture.Client();
        var csrf = await Csrf(client); var id = Guid.NewGuid(); var path = $"/api/v1/websites/certificates/{id:D}";
        using (var request = Write(client, HttpMethod.Put, path + "/self-signed", csrf, JsonContent.Create(CertificateBody())))
        using (var saved = await client.SendAsync(request)) Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var write = fixture.Certificates.LastWrite;
        using (var response = await client.GetAsync(path + "/inspection?expectedVersion=1"))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Contains("no-store", response.Headers.CacheControl!.ToString(), StringComparison.Ordinal);
            var text = await response.Content.ReadAsStringAsync();
            Assert.DoesNotContain("PRIVATE KEY", text); Assert.DoesNotContain("certificateChainPem", text);
            Assert.DoesNotContain("protectedKey", text); Assert.DoesNotContain("informationJson", text);
            var value = (await response.Content.ReadFromJsonAsync<WebsiteCertificateInspectionResult>())!;
            Assert.Equal(id, value.CertificateId); Assert.Equal(1, value.CertificateVersion);
            Assert.Equal(write!.PublicSha256, value.PublicSha256); Assert.False(value.Report.SystemChainTrusted);
            Assert.Equal("Unknown", value.Report.RevocationStatus); Assert.False(value.Report.NetworkChecksPerformed);
        }
        Assert.Same(write, fixture.Certificates.LastWrite); Assert.Equal(2, fixture.Certificates.PublicReads);
        var online = path + "/inspection/online";
        using (var check = Write(client, HttpMethod.Post, online, csrf, JsonContent.Create(new { expectedVersion = 1, confirmed = true })))
        using (var response = await client.SendAsync(check))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.True(response.Headers.CacheControl!.NoStore);
            var result = await response.Content.ReadFromJsonAsync<WebsiteOnlineInspectionResult>();
            Assert.Equal(id, result!.CertificateId);
            Assert.Equal("Unknown", result.Report.Status);
            Assert.Empty(result.Report.Entries);
        }
        foreach (var body in new object[] { new { expectedVersion = 1, confirmed = false },
            new { expectedVersion = 1, confirmed = true, names = "ignored" }, new { expectedVersion = 1 } })
        {
            using var invalid = Write(client, HttpMethod.Post, online, csrf, JsonContent.Create(body));
            using var refused = await client.SendAsync(invalid);
            Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        }
        using var peer = await fixture.Client("peer");
        Assert.Equal(HttpStatusCode.NotFound, (await peer.GetAsync(path + "/inspection?expectedVersion=1")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await client.GetAsync(path + "/inspection?expectedVersion=2")).StatusCode);
        using (var request = Write(client, HttpMethod.Post, path + "/delete", csrf, JsonContent.Create(new { expectedVersion = 1, confirmed = true })))
        using (var deleted = await client.SendAsync(request)) Assert.Equal(HttpStatusCode.OK, deleted.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(path + "/inspection?expectedVersion=1")).StatusCode);
    }

    [Theory]
    [InlineData("anonymous", false, HttpStatusCode.Unauthorized)]
    [InlineData("ordinary", false, HttpStatusCode.Forbidden)]
    [InlineData("forged-admin", true, HttpStatusCode.Forbidden)]
    public async Task CertificateInspectionRejectsUnprivilegedOrForgedIdentity(string subject, bool admin, HttpStatusCode status)
    {
        await using var fixture = await Fixture.Start(); using var client = await fixture.Client(subject, admin);
        using var response = await client.GetAsync($"/api/v1/websites/certificates/{Guid.NewGuid():D}/inspection?expectedVersion=1");
        Assert.Equal(status, response.StatusCode); Assert.Equal(0, fixture.Certificates.PublicReads);
    }

    [Theory]
    [InlineData("")]
    [InlineData("?expectedVersion=0")]
    [InlineData("?expectedVersion=-1")]
    [InlineData("?expectedVersion=bad")]
    [InlineData("?expectedVersion=1&expectedVersion=2")]
    [InlineData("?expectedVersion=1&hostname=ignored.test")]
    public async Task CertificateInspectionRejectsMissingInvalidOrAmbiguousVersion(string query)
    {
        await using var fixture = await Fixture.Start(); using var client = await fixture.Client();
        using var response = await client.GetAsync($"/api/v1/websites/certificates/{Guid.NewGuid():D}/inspection" + query);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode); Assert.Equal(0, fixture.Certificates.PublicReads);
    }

    [Fact]
    public async Task CertificateInspectionDiscardsAReportWhenCurrentPermissionIsRevoked()
    {
        await using var fixture = await Fixture.Start(); using var client = await fixture.Client();
        var csrf = await Csrf(client); var id = Guid.NewGuid(); var path = $"/api/v1/websites/certificates/{id:D}";
        using (var request = Write(client, HttpMethod.Put, path + "/self-signed", csrf, JsonContent.Create(CertificateBody())))
        using (var saved = await client.SendAsync(request)) Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        fixture.Certificates.AfterPublicRead = count => { if (count == 2) fixture.Directory.Administrator = false; };
        using var response = await client.GetAsync(path + "/inspection?expectedVersion=1");
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.DoesNotContain("leafSha256", await response.Content.ReadAsStringAsync());
    }
}
