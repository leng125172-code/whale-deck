using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using WhaleDeck.Application.Sites;
using WhaleDeck.Infrastructure.Persistence;

namespace WhaleDeck.IntegrationTests.Api;

public sealed partial class WebsiteHttpTests
{
    // Called by the isolated Pebble/PostgreSQL process after the CA has been stopped.
    internal static async Task<WebsiteCertificateResult> StoreIssuedOrderAsync(DbContextOptions<PlatformDbContext> options,
        IDataProtectionProvider protection, IWebsiteAcmeClient acme, WebsitePublicationPolicy runtime,
        WebsiteAcmeRequest spec, string displayName)
    {
        await using var fixture = await Fixture.Start(certificateDatabase: options, orderProtection: protection, acme: acme);
        fixture.Backend.AcmePolicy = runtime;
        const string path = "/api/v1/websites/certificates/acme";
        using var client = await fixture.Client();
        using var peer = await fixture.Client("peer");
        using var reader = await fixture.Client("reader", false);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.GetAsync(path)).StatusCode);
        Assert.Empty((await peer.GetFromJsonAsync<WebsiteAcmePage>(path))!.Items);
        var page = await client.GetStringAsync(path);
        Assert.DoesNotContain("protected", page, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("acceptedTerms", page, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("localhost", page, StringComparison.OrdinalIgnoreCase);
        var pending = Assert.Single((await client.GetFromJsonAsync<WebsiteAcmePage>(path))!.Items);
        Assert.Equal(spec.Id, pending.Id);
        Assert.Equal("Issued", pending.State);
        Assert.Equal(spec.Domains, pending.Domains);
        var storePath = $"{path}/{spec.Id:D}/store";
        var csrf = await Csrf(client);
        var body = new { spec.CertificateId, expectedVersion = spec.ExpectedCertificateVersion, displayName, confirmed = true };
        using (var request = Write(client, HttpMethod.Post, storePath, csrf, JsonContent.Create(body), Guid.NewGuid()))
            Assert.Equal(HttpStatusCode.BadRequest, (await client.SendAsync(request)).StatusCode);
        using (var request = Write(client, HttpMethod.Post, storePath, csrf, JsonContent.Create(body), spec.Id))
        {
            request.Headers.Remove("X-XSRF-TOKEN");
            Assert.Equal(HttpStatusCode.BadRequest, (await client.SendAsync(request)).StatusCode);
        }
        using (var request = Write(peer, HttpMethod.Post, storePath, await Csrf(peer), JsonContent.Create(body), spec.Id))
            Assert.Equal(HttpStatusCode.NotFound, (await peer.SendAsync(request)).StatusCode);
        using (var request = Write(client, HttpMethod.Post, storePath, csrf, JsonContent.Create(body with { confirmed = false }), spec.Id))
            Assert.Equal(HttpStatusCode.BadRequest, (await client.SendAsync(request)).StatusCode);
        using (var request = Write(client, HttpMethod.Post, storePath, csrf, JsonContent.Create(body with { expectedVersion = 1L }), spec.Id))
            Assert.Equal(HttpStatusCode.Conflict, (await client.SendAsync(request)).StatusCode);
        async Task<WebsiteCertificateResult> Submit()
        {
            using var request = Write(client, HttpMethod.Post, storePath, csrf, JsonContent.Create(body), spec.Id);
            using var response = await client.SendAsync(request);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return (await response.Content.ReadFromJsonAsync<WebsiteCertificateResult>())!;
        }
        var results = await Task.WhenAll(Submit(), Submit());
        var first = Assert.Single(results, r => !r.Replayed);
        Assert.Equal(first.Certificate.Information.Sha256, Assert.Single(results, r => r.Replayed).Certificate.Information.Sha256);
        Assert.True((await Submit()).Replayed);
        Assert.Equal("Stored", Assert.Single((await client.GetFromJsonAsync<WebsiteAcmePage>(path))!.Items).State);
        var entry = await client.GetFromJsonAsync<WebsiteCertificateEntry>($"/api/v1/websites/certificates/{spec.CertificateId:D}");
        Assert.Equal("stored", entry!.KeyState);
        return first;
    }
}
