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
using WhaleDeck.Infrastructure.Agent;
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
        var actor = new TerminalActor("owner", null, [], WhaleDeck.Application.Services.BffSessionValidation.Binding(new string('a', 64)), "native-acme", null);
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
        var keys = new WebsiteCertificateKeyProtector(protection);
        var store = new WebsiteAcmeOrders(db, protection, client, TimeProvider.System, keys);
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
            // The storage test supplies a route. The separate BFF test derives it from the publication.
            var route = new WebsiteAcmeRoute(actor.Subject, actor.LoginBinding, result.Request, "test-host", "generation", "[]");
            Assert.Equal("Queued", (await store.EnqueueAsync(actor, route, Allowed, ct)).State);
            var blocked = await Assert.ThrowsAsync<PostgresException>(() =>
                db.GetService<IMigrator>().MigrateAsync("20261215101004_WebsiteAcmeCertificateStorage", ct));
            Assert.Equal("WEBSITE_ACME_VERIFICATION_PENDING", blocked.MessageText);
            // EF commits each migration separately. Reapply the newer schema after exercising the older guard.
            Assert.Contains("20261215110914_WebsiteAcmeVerification", await db.Database.GetAppliedMigrationsAsync(ct));
            Assert.Equal("Queued", (await store.ReadAsync(actor, Id, Allowed, ct)).State);
            await db.Database.MigrateAsync(ct);
            Assert.Equal("Queued", (await store.ReadAsync(actor, Id, Allowed, ct)).State);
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
        var otherRing = new WebsiteAcmeOrders(db, new EphemeralDataProtectionProvider(), client, TimeProvider.System, keys);
        await Assert.ThrowsAsync<InvalidOperationException>(() => otherRing.ReadAsync(actor, Id, Allowed, ct));
        var publisher = new NativeWebsiteAcmeTests.Publisher();
        if (phase == "interrupt")
        {
            Assert.Equal("Queued", status.State);
            var work = Assert.IsType<WebsiteAcmeVerification>(await store.ClaimAsync(ct));
            Assert.Equal(actor.LoginBinding, work.Actor.LoginBinding);
            await store.CompleteAsync(actor, saved, publisher, async current =>
            {
                if (!publisher.Active) return;
                var claimed = await db.Set<WebsiteAcmeOrderRecord>().AsNoTracking().SingleAsync(current);
                Assert.NotNull(claimed.Lease);
                Assert.True(claimed.LeaseUntilUtc > DateTimeOffset.UtcNow);
                // This test host lives in the isolated runner. Exit without unwinding the claim.
                await File.WriteAllTextAsync("/tmp/acme-interrupted", "claimed", current);
                Environment.Exit(73);
            }, ct, work.Lease);
            Assert.Fail("The interruption point was not reached.");
        }
        if (phase == "issue")
        {
            Assert.Equal("claimed", await File.ReadAllTextAsync("/tmp/acme-interrupted", ct));
            var busy = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                store.CompleteAsync(actor, saved, publisher, Allowed, ct));
            Assert.Equal("WEBSITE_ACME_CHANGED", busy.Message);
            Assert.Equal(0, publisher.Published);
            Assert.Equal("Verifying", status.State);
            Assert.Null(await store.ClaimAsync(ct));
            store = new WebsiteAcmeOrders(db, protection, client, new AfterLease(), keys);
            Assert.Equal("Queued", (await store.SubmitAsync(actor, saved, Allowed, ct)).State);
            var work = Assert.IsType<WebsiteAcmeVerification>(await store.ClaimAsync(ct));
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
                _ => publisher.Active ? throw new UnauthorizedAccessException() : Task.CompletedTask, ct, work.Lease));
            Assert.False(publisher.Active);
            await store.FinishAttemptAsync(work, false, ct);
            Assert.Equal("VerificationFailed", (await store.ReadAsync(actor, Id, Allowed, ct)).State);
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
        // A previously issued order must remain readable when a pre-archive database is upgraded.
        await db.GetService<IMigrator>().MigrateAsync("20261215092342_WebsiteAcmeOrders", ct);
        await db.Database.MigrateAsync(ct);
        Assert.False(db.Database.HasPendingModelChanges());
        using var original = await store.CompleteAsync(actor, saved, publisher, Allowed, ct);
        Assert.Equal(await File.ReadAllTextAsync("/tmp/issued.sha256", ct), original.Information.Sha256);
        Assert.Equal(0, publisher.Published);
        var record = await db.Set<WebsiteAcmeOrderRecord>().AsNoTracking().SingleAsync(ct);
        var account = await db.Set<WebsiteAcmeAccountRecord>().AsNoTracking().SingleAsync(ct);
        var key = original.ExportPkcs8PrivateKey();
        try
        {
            foreach (var bytes in new[] { account.ProtectedKey, record.ProtectedKey!, record.ProtectedRequest,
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
        var events = await db.AuditEvents.AsNoTracking().Where(a => a.TargetId == Id.ToString("D"))
            .Select(a => new { a.Action, a.Result }).ToArrayAsync(ct);
        string[] expected = ["account", "submitting", "receipt", "ordered", "queued", "verifying", "verifying",
            "verification_failed", "issued"];
        Assert.Equal(expected.Select(name => "websites.acme." + name).Order(StringComparer.Ordinal),
            events.Select(e => e.Action).Order(StringComparer.Ordinal));
        Assert.Equal("websites.acme.verification_failed", Assert.Single(events, e => e.Result == "Failed").Action);
        var web = new SiteListener("0.0.0.0", 80);
        var plan = StaticSiteRuntimePlan.CreateAllocated(StaticSiteConfiguration.Create([], []), [web]);
        var binding = WebsiteRuntimeBinding.Create("whaledeck.sites", "whaledeck.files.sites", new string('f', 64), plan.TopologySha256, [web]);
        var runtime = new WebsitePublicationPolicy(binding, [], true);
        const string label = "测试签发";
        await Assert.ThrowsAsync<KeyNotFoundException>(() => store.StoreAsync(actor with { Subject = "other" }, Id, label, runtime, Allowed, ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.StoreAsync(actor, Id, label, runtime, Allowed, ct));
        var routing = new StaticSiteDefinition(saved.SiteId, [web], Names) { AllowHttp01 = true };
        var draft = WebsiteDraftWrite.Create(actor, Guid.NewGuid(), "Create", 0, "签发测试", binding.ContentRootId, routing);
        await new WebsiteDraftRepository(db, TimeProvider.System).WriteAsync(draft, [], Allowed, ct);
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.StoreAsync(actor, Id, label, runtime, Allowed, ct));
        var command = WebsitePublicationCommand.Create(actor, Guid.NewGuid(), saved.SiteId, 1, 0, 0, "Publish", binding);
        var sites = new WebsitePublicationRepository(db, TimeProvider.System);
        var queued = await sites.EnqueueAsync(command, [], Allowed, ct);
        var lease = await sites.StartAsync(actor, queued.Id, queued.Version, Allowed, ct);
        // This receipt is a metadata fixture. No Agent or public website is involved in the storage test.
        var intent = lease.Intent;
        var receipt = new WebsitePublicationReceipt(intent.Id, intent.RuntimeInstanceId, intent.PreviousGeneration,
            intent.TargetGeneration, intent.TopologySha256, "Applied");
        await sites.FinishAsync(actor, intent.Id, lease.Token, receipt, Allowed, ct);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            store.StoreAsync(actor, Id, label, new WebsitePublicationPolicy(binding, [], false), Allowed, ct));
        var unpublish = WebsitePublicationCommand.Create(actor, Guid.NewGuid(), saved.SiteId, 1, 1, 1, "Unpublish", binding);
        var busySite = await sites.EnqueueAsync(unpublish, [], Allowed, ct);
        var busyFailure = await Assert.ThrowsAsync<InvalidOperationException>(() => store.StoreAsync(actor, Id, label, runtime, Allowed, ct));
        Assert.Equal("WEBSITE_ACME_PUBLICATION_CHANGED", busyFailure.Message);
        await sites.CancelQueuedAsync(actor, busySite.Id, busySite.Version, Allowed, ct);
        var attempts = 0;
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => store.StoreAsync(actor, Id, label, runtime,
            _ => ++attempts == 3 ? throw new UnauthorizedAccessException() : Task.CompletedTask, ct));
        Assert.Equal(3, attempts);
        Assert.False(await db.WebsiteCertificates.AnyAsync(ct));
        Assert.False(await db.WebsiteCertificateChanges.AnyAsync(ct));
        Assert.Equal("Issued", (await store.ReadAsync(actor, Id, Allowed, ct)).State);
        var resultStored = await Api.WebsiteHttpTests.StoreIssuedOrderAsync(options, protection, client, runtime, saved, label);
        Assert.False(resultStored.Replayed);
        Assert.Equal("Acme", resultStored.Certificate.Origin);
        Assert.Equal(original.Information.Sha256, resultStored.Certificate.Information.Sha256);
        var repository = new WebsiteCertificateRepository(db, keys, TimeProvider.System);
        Assert.Equal("stored", (await repository.FindAsync(actor.Subject, saved.CertificateId, ct))!.KeyState);
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.StoreAsync(actor, Id, "不同名称", runtime, Allowed, ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            store.StoreAsync(actor with { LoginBinding = new string('B', 64) }, Id, label, runtime, Allowed, ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.CompleteAsync(actor, saved, publisher, Allowed, ct));
        var archived = await db.Set<WebsiteAcmeOrderRecord>().AsNoTracking().SingleAsync(ct);
        Assert.Equal("Stored", archived.State);
        Assert.Null(archived.ProtectedKey);
        Assert.Null(archived.ProtectedChain);
        Assert.Null(archived.ProtectedOrder);
        Assert.Equal(1, await db.WebsiteCertificateChanges.CountAsync(ct));
        Assert.Equal(1, await db.AuditEvents.CountAsync(a => a.Action == "websites.acme.stored", ct));
        Assert.Equal(1, await db.AuditEvents.CountAsync(a => a.Action == "websites.certificates.save", ct));
        Assert.Equal(1, (await db.WebsitePublicationHosts.AsNoTracking().SingleAsync(ct)).PublishedVersion);
        Assert.Equal(0, publisher.Published);
        var deletion = new WebsiteCertificateWrite(actor.Subject, actor.LoginBinding!, actor.TraceId, Guid.NewGuid(),
            saved.CertificateId, 1, "Delete", WebsiteCertificateManagement.Digest("delete"), "", "", "", "", "", null);
        await repository.WriteAsync(deletion, Allowed, ct);
        Assert.Null((await db.WebsiteCertificates.AsNoTracking().SingleAsync(ct)).ProtectedKey);
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.CompleteAsync(actor, saved, publisher, Allowed, ct));
        Assert.Null(await repository.FindAsync(actor.Subject, saved.CertificateId, ct));
        var uncertain = new WebsiteAcmeOrders(db, protection, new LostResult(), TimeProvider.System, keys);
        var unknown = saved with { Id = Guid.NewGuid(), CertificateId = Guid.NewGuid() };
        await Assert.ThrowsAsync<IOException>(() => uncertain.SubmitAsync(actor, unknown, Allowed, ct));
        Assert.Equal("Submitting", (await uncertain.SubmitAsync(actor, unknown, Allowed, ct)).State);
        await Assert.ThrowsAsync<InvalidOperationException>(() => uncertain.SubmitAsync(actor, unknown with { Id = Guid.NewGuid() }, Allowed, ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => uncertain.CompleteAsync(actor, unknown, publisher, Allowed, ct));
        var downgrade = await Assert.ThrowsAsync<PostgresException>(() => db.GetService<IMigrator>().MigrateAsync(Previous, ct));
        Assert.Contains("website_acme_downgrade_requires_empty_history", downgrade.MessageText, StringComparison.Ordinal);
        await db.Database.MigrateAsync(ct);
        await Assert.ThrowsAsync<InvalidOperationException>(() => uncertain.ReviewAsync(actor, unknown, Allowed, ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            uncertain.CloseAsync(actor, unknown.Id, unknown.CertificateId, "Submitting", Allowed, ct));
        var later = new WebsiteAcmeOrders(db, protection, new LostResult(), new AfterLease(), keys);
        await Assert.ThrowsAsync<KeyNotFoundException>(() =>
            later.CloseAsync(actor with { Subject = "other" }, unknown.Id, unknown.CertificateId, "Submitting", Allowed, ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            later.CloseAsync(actor, unknown.Id, unknown.CertificateId, "ReceiptPending", Allowed, ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            later.CloseAsync(actor, unknown.Id, Guid.NewGuid(), "Submitting", Allowed, ct));
        var closeChecks = 0;
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            later.CloseAsync(actor, unknown.Id, unknown.CertificateId, "Submitting",
                _ => ++closeChecks == 2 ? throw new UnauthorizedAccessException() : Task.CompletedTask, ct));
        Assert.Equal("Submitting", (await later.ReadAsync(actor, unknown.Id, Allowed, ct)).State);
        for (var i = 0; i < 2; i++)
            Assert.Equal("Closed", (await later.CloseAsync(actor, unknown.Id, unknown.CertificateId, "Submitting", Allowed, ct)).State);
        var closed = await db.Set<WebsiteAcmeOrderRecord>().AsNoTracking().SingleAsync(r => r.Id == unknown.Id, ct);
        Assert.Null(closed.ProtectedKey);
        Assert.Null(closed.ProtectedOrder);
        Assert.Equal(1, await db.AuditEvents.CountAsync(a => a.Action == "websites.acme.closed", ct));
        Assert.Equal("Closed", (await later.SubmitAsync(actor, unknown, Allowed, ct)).State);
        await Assert.ThrowsAsync<IOException>(() => later.SubmitAsync(actor, unknown with { Id = Guid.NewGuid() }, Allowed, ct));
        var refused = await Assert.ThrowsAsync<PostgresException>(() =>
            db.GetService<IMigrator>().MigrateAsync("20261215110914_WebsiteAcmeVerification", ct));
        Assert.Equal("WEBSITE_ACME_RECEIPTS_REQUIRE_CURRENT_SCHEMA", refused.MessageText);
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
            Func<CancellationToken, Task> authorize, CancellationToken token, Func<CancellationToken, Task>? beforeSubmit = null,
            Func<WebsiteAcmeOrder, CancellationToken, Task>? onReceipt = null)
        {
            await beforeSubmit!(token);
            throw new IOException();
        }
        public Task CheckReceiptAsync(WebsiteAcmeOrder order, ECDsa account, IReadOnlyList<string> domains,
            Func<CancellationToken, Task> authorize, CancellationToken token) => throw new NotSupportedException();
        public Task<WebsiteCertificateMaterial> CompleteAsync(WebsiteAcmeOrder order, ECDsa account, ECDsa certificate,
            IReadOnlyList<string> domains, IWebsiteAcmeChallenges challenges, Func<CancellationToken, Task> authorize,
            CancellationToken token) => throw new NotSupportedException();
    }
}
