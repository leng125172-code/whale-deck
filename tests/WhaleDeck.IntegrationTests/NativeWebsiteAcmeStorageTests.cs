using System.Net;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using WhaleDeck.Application.Models;
using WhaleDeck.Application.Sites;
using WhaleDeck.Domain.Entities;
using WhaleDeck.Infrastructure.Persistence;
using WhaleDeck.Infrastructure.Sites;

namespace WhaleDeck.IntegrationTests;

public sealed class PebbleStorageFactAttribute : FactAttribute
{
    public PebbleStorageFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("WHALEDECK_ISOLATED_PEBBLE") != "1" ||
            Environment.GetEnvironmentVariable("WHALEDECK_ACME_PHASE") is null)
            Skip = "Requires isolated PostgreSQL and Pebble.";
    }
}

public sealed class NativeWebsiteAcmeStorageTests
{
    private static readonly Uri DirectoryUrl = new("https://localhost:14000/dir");
    private static readonly string[] Names = ["alpha.whaledeck.test", "beta.whaledeck.test"];
    private static readonly Guid Id = new("31111111-1111-4111-8111-111111111111");
    private const string Previous = "20261215081141_WebsiteCertificateRevocations";

    [PebbleStorageFact]
    public async Task ResumeAcrossSeparateTestProcesses()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var ct = deadline.Token;
        var phase = Environment.GetEnvironmentVariable("WHALEDECK_ACME_PHASE");
        var actor = new TerminalActor("test-owner", null, [], new string('a', 64), "native-acme", null);
        var options = new DbContextOptionsBuilder<PlatformDbContext>()
            .UseNpgsql("Host=/run/acme-pg;Database=wd_acme;Username=wd_acme;Pooling=false",
                config => config.EnableRetryOnFailure(2)).Options;
        await using var db = new PlatformDbContext(options);
        var services = new ServiceCollection();
        services.AddDataProtection().SetApplicationName("WhaleDeck.Acme.Tests")
            .PersistKeysToFileSystem(new DirectoryInfo("/tmp/acme-test-keys"));
        await using var provider = services.BuildServiceProvider();
        var protection = provider.GetRequiredService<IDataProtectionProvider>();
        using var client = new WebsiteAcmeClient(DirectoryUrl);
        var store = new WebsiteAcmeOrders(db, protection, client, TimeProvider.System);
        if (phase == "submit")
        {
            await db.GetService<IMigrator>().MigrateAsync(Previous, ct);
            await db.Database.MigrateAsync(ct);
            Assert.False(db.Database.HasPendingModelChanges());
            var spec = new WebsiteAcmeRequest(Id, Guid.NewGuid(), 1, Guid.NewGuid(), 0, Names, await client.TermsAsync(ct));
            var checks = 0;
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => store.SubmitAsync(actor, spec,
                _ => ++checks == 3 ? throw new UnauthorizedAccessException() : Task.CompletedTask, ct));
            Assert.Equal(0, await db.Set<WebsiteAcmeAccountRecord>().CountAsync(ct));
            var result = await store.SubmitAsync(actor, spec, Allowed, ct);
            Assert.Equal("Ordered", result.State);
            Assert.Equal(1, await db.Set<WebsiteAcmeAccountRecord>().CountAsync(ct));
            Assert.Equal(1, await db.Set<WebsiteAcmeOrderRecord>().CountAsync(ct));
            await File.WriteAllTextAsync("/tmp/submit.pid", Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture), ct);
            return;
        }
        Assert.NotEqual(await File.ReadAllTextAsync("/tmp/submit.pid", ct), Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Assert.Empty(await db.Database.GetPendingMigrationsAsync(ct));
        var status = await store.ReadAsync(actor, Id, Allowed, ct);
        var saved = status.Request;
        Assert.Equal(Names, saved.Domains);
        await Assert.ThrowsAsync<KeyNotFoundException>(() => store.ReadAsync(actor with { Subject = "other" }, Id, Allowed, ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.SubmitAsync(actor, saved with { PublishedVersion = 2 }, Allowed, ct));
        var otherRing = new WebsiteAcmeOrders(db, new EphemeralDataProtectionProvider(), client, TimeProvider.System);
        await Assert.ThrowsAsync<InvalidOperationException>(() => otherRing.ReadAsync(actor, Id, Allowed, ct));
        var publisher = new NativeWebsiteAcmeTests.Publisher();
        if (phase == "interrupt")
        {
            await store.CompleteAsync(actor, saved, publisher, async current =>
            {
                if (!publisher.Active) return;
                var claimed = await db.Set<WebsiteAcmeOrderRecord>().AsNoTracking().SingleAsync(current);
                Assert.NotNull(claimed.Lease);
                Assert.True(claimed.LeaseUntilUtc > DateTimeOffset.UtcNow);
                // This test host lives in the isolated runner. Exit without unwinding the claim.
                await File.WriteAllTextAsync("/tmp/acme-interrupted", "claimed", current);
                Environment.Exit(73);
            }, ct);
            Assert.Fail("The interruption point was not reached.");
        }
        if (phase == "issue")
        {
            Assert.Equal("claimed", await File.ReadAllTextAsync("/tmp/acme-interrupted", ct));
            var busy = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                store.CompleteAsync(actor, saved, publisher, Allowed, ct));
            Assert.Equal("WEBSITE_ACME_CHANGED", busy.Message);
            Assert.Equal(0, publisher.Published);
            store = new WebsiteAcmeOrders(db, protection, client, new AfterLease());
            Assert.Equal("Ordered", status.State);
            Assert.Equal("Ordered", (await store.SubmitAsync(actor, saved, Allowed, ct)).State);
            await Assert.ThrowsAsync<InvalidOperationException>(() => store.SubmitAsync(actor, saved with { Id = Guid.NewGuid() }, Allowed, ct));
            var builder = WebApplication.CreateBuilder();
            builder.Configuration["AllowedHosts"] = string.Join(';', Names);
            builder.Logging.ClearProviders();
            builder.WebHost.ConfigureKestrel(server => server.Listen(IPAddress.Loopback, 5002));
            await using var app = builder.Build();
            app.MapGet("/.well-known/acme-challenge/{value}", (HttpContext context, string value) =>
                publisher.Resolve(context.Request.Host.Host, value));
            await app.StartAsync(ct);
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => store.CompleteAsync(actor, saved, publisher,
                _ => publisher.Active ? throw new UnauthorizedAccessException() : Task.CompletedTask, ct));
            Assert.False(publisher.Active);
            Assert.Null((await db.Set<WebsiteAcmeOrderRecord>().AsNoTracking().SingleAsync(ct)).Lease);
            using var certificate = await store.CompleteAsync(actor, saved, publisher, Allowed, ct);
            Assert.Equal(Names, publisher.Verified.Order(StringComparer.Ordinal));
            Assert.Equal(Names, certificate.Information.DnsNames);
            await File.WriteAllTextAsync("/tmp/issued.sha256", certificate.Information.Sha256, ct);
            await File.WriteAllTextAsync("/tmp/issue.pid", Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture), ct);
            await app.StopAsync(ct);
            return;
        }

        Assert.Equal("recover", phase);
        Assert.NotEqual(await File.ReadAllTextAsync("/tmp/issue.pid", ct), Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal("Issued", status.State);
        using var original = await store.CompleteAsync(actor, saved, publisher, Allowed, ct);
        Assert.Equal(await File.ReadAllTextAsync("/tmp/issued.sha256", ct), original.Information.Sha256);
        Assert.Equal(0, publisher.Published);
        var record = await db.Set<WebsiteAcmeOrderRecord>().AsNoTracking().SingleAsync(ct);
        var account = await db.Set<WebsiteAcmeAccountRecord>().AsNoTracking().SingleAsync(ct);
        var key = original.ExportPkcs8PrivateKey();
        try
        {
            foreach (var bytes in new[] { account.ProtectedKey, record.ProtectedKey, record.ProtectedRequest,
                record.ProtectedOrder!, record.ProtectedChain! })
            {
                Assert.False(bytes.AsSpan().IndexOf(key) >= 0);
                var text = Encoding.ASCII.GetString(bytes);
                Assert.DoesNotContain("localhost", text, StringComparison.Ordinal);
                Assert.DoesNotContain(Names[0], text, StringComparison.Ordinal);
                Assert.DoesNotContain("CERTIFICATE", text, StringComparison.Ordinal);
            }
        }
        finally { CryptographicOperations.ZeroMemory(key); }
        Assert.Equal(4, await db.AuditEvents.CountAsync(a => a.TargetId == Id.ToString("D"), ct));
        var uncertain = new WebsiteAcmeOrders(db, protection, new LostResult(), TimeProvider.System);
        var unknown = saved with { Id = Guid.NewGuid(), CertificateId = Guid.NewGuid() };
        await Assert.ThrowsAsync<IOException>(() => uncertain.SubmitAsync(actor, unknown, Allowed, ct));
        Assert.Equal("Submitting", (await uncertain.SubmitAsync(actor, unknown, Allowed, ct)).State);
        await Assert.ThrowsAsync<InvalidOperationException>(() => uncertain.SubmitAsync(actor, unknown with { Id = Guid.NewGuid() }, Allowed, ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => uncertain.CompleteAsync(actor, unknown, publisher, Allowed, ct));
        var downgrade = await Assert.ThrowsAsync<PostgresException>(() => db.GetService<IMigrator>().MigrateAsync(Previous, ct));
        Assert.Contains("website_acme_downgrade_requires_empty_history", downgrade.MessageText, StringComparison.Ordinal);
    }

    private static Task Allowed(CancellationToken token) { token.ThrowIfCancellationRequested(); return Task.CompletedTask; }

    private sealed class AfterLease : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UtcNow.AddMinutes(13);
    }

    private sealed class LostResult : IWebsiteAcmeClient
    {
        public Uri DirectoryUrl => NativeWebsiteAcmeStorageTests.DirectoryUrl;
        public Task<string?> TermsAsync(CancellationToken token) => throw new NotSupportedException();
        public async Task<WebsiteAcmeOrder> OrderAsync(ECDsa account, IReadOnlyList<string> domains, string? acceptedTerms,
            Func<CancellationToken, Task> authorize, CancellationToken token, Func<CancellationToken, Task>? beforeSubmit = null)
        {
            await beforeSubmit!(token);
            throw new IOException();
        }
        public Task<WebsiteCertificateMaterial> CompleteAsync(WebsiteAcmeOrder order, ECDsa account, ECDsa certificate,
            IReadOnlyList<string> domains, IWebsiteAcmeChallenges challenges, Func<CancellationToken, Task> authorize,
            CancellationToken token) => throw new NotSupportedException();
    }
}
