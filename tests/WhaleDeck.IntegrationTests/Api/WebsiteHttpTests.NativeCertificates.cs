using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using WhaleDeck.Application.Sites;
using WhaleDeck.Infrastructure.Persistence;

namespace WhaleDeck.IntegrationTests.Api;

public sealed partial class WebsiteHttpTests
{
    private static readonly string[] InspectionReplacementNames = ["replacement.test"];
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
        var capture = new PublicCertificateSelectCapture();
        var capturedOptions = new DbContextOptionsBuilder<PlatformDbContext>(options).AddInterceptors(capture).Options;
        // A different key provider cannot decrypt the saved private key; public inspection still works.
        await using (var missingKeyFixture = await Fixture.Start(certificateDatabase: capturedOptions))
        using (var missingKeyClient = await missingKeyFixture.Client())
        {
            Assert.Equal("unavailable", (await missingKeyClient.GetFromJsonAsync<WebsiteCertificateEntry>(path))!.KeyState);
            using var response = await missingKeyClient.GetAsync(path + "/inspection?expectedVersion=1");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var inspection = (await response.Content.ReadFromJsonAsync<WebsiteCertificateInspectionResult>())!;
            Assert.Equal(first.Certificate.Information.Sha256, inspection.Report.LeafSha256);
            Assert.Equal(2, capture.Commands.Count);
            Assert.All(capture.Commands, sql =>
            {
                Assert.DoesNotContain("protected_key", sql, StringComparison.Ordinal);
                Assert.Contains("owner_subject", sql, StringComparison.Ordinal);
            });
        }
        await using (var db = new PlatformDbContext(options))
        await using (var transaction = await db.Database.BeginTransactionAsync())
        {
            var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => new WebsiteCertificatePublicReader(db).ReadAsync("owner", id, default));
            Assert.Equal("WEBSITE_CERTIFICATE_CHECK_REQUIRES_CURRENT_READ", failure.Message);
        }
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
        Assert.Equal(HttpStatusCode.NotFound, (await peer.GetAsync(path + "/inspection?expectedVersion=1")).StatusCode);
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
        await VerifyNativeInspectionReplacementAsync(options);
    }

    private static async Task VerifyNativeInspectionReplacementAsync(DbContextOptions<PlatformDbContext> options)
    {
        var ready = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var capture = new PublicCertificateSelectCapture
        {
            AfterFirstRead = async () => { ready.TrySetResult(true); await release.Task.WaitAsync(TimeSpan.FromSeconds(10)); }
        };
        var scoped = new DbContextOptionsBuilder<PlatformDbContext>(options).AddInterceptors(capture).Options;
        await using var fixture = await Fixture.Start(certificateDatabase: scoped);
        using var client = await fixture.Client(); var csrf = await Csrf(client);
        var id = Guid.NewGuid(); var path = $"/api/v1/websites/certificates/{id:D}";
        using (var request = Write(client, HttpMethod.Put, path + "/self-signed", csrf, JsonContent.Create(CertificateBody())))
        using (var saved = await client.SendAsync(request)) Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var inspection = client.GetAsync(path + "/inspection?expectedVersion=1");
        try
        {
            await ready.Task.WaitAsync(TimeSpan.FromSeconds(10));
            using var request = Write(client, HttpMethod.Put, path + "/self-signed", csrf,
                JsonContent.Create(new { displayName = "检查期间替换", expectedVersion = 1, names = InspectionReplacementNames, algorithm = "EcdsaP256", days = 30 }));
            using var replaced = await client.SendAsync(request); Assert.Equal(HttpStatusCode.OK, replaced.StatusCode);
        }
        finally { release.TrySetResult(true); }
        using var rejected = await inspection;
        Assert.Equal(HttpStatusCode.Conflict, rejected.StatusCode);
        Assert.DoesNotContain("leafSha256", await rejected.Content.ReadAsStringAsync());
        Assert.Equal(2, capture.Commands.Count);
        using var deletion = Write(client, HttpMethod.Post, path + "/delete", csrf, JsonContent.Create(new { expectedVersion = 2, confirmed = true }));
        using var deleted = await client.SendAsync(deletion); Assert.Equal(HttpStatusCode.OK, deleted.StatusCode);
    }

    private sealed class PublicCertificateSelectCapture : DbCommandInterceptor
    {
        public List<string> Commands { get; } = [];
        public Func<Task>? AfterFirstRead { get; init; }
        public override async ValueTask<DbDataReader> ReaderExecutedAsync(DbCommand command, CommandExecutedEventData eventData,
            DbDataReader result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.StartsWith("SELECT", StringComparison.Ordinal) &&
                command.CommandText.Contains("certificate_chain_pem", StringComparison.Ordinal) &&
                command.CommandText.Contains("information_json", StringComparison.Ordinal) &&
                command.CommandText.Contains("public_sha256", StringComparison.Ordinal) &&
                !command.CommandText.Contains("protected_key", StringComparison.Ordinal))
            {
                Commands.Add(command.CommandText);
                if (Commands.Count == 1 && AfterFirstRead is not null) await AfterFirstRead();
            }
            return result;
        }
    }
}
