using System.Net;
using System.Net.Http.Json;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using WhaleDeck.Agent.Services;
using WhaleDeck.Agent.Sites;
using WhaleDeck.Application.Models;
using WhaleDeck.Application.Services;
using WhaleDeck.Application.Sites;
using WhaleDeck.Contracts;
using WhaleDeck.Infrastructure.Agent;
using WhaleDeck.Infrastructure.Persistence;
using Rpc = WhaleDeck.Contracts.Agent.V1;

namespace WhaleDeck.IntegrationTests.Api;

public sealed partial class WebsiteHttpTests
{
    // The isolated Nginx pair has no access to Docker. Supply the registration and advertised capabilities in-process.
    private sealed class Http01Capabilities : Rpc.AgentService.AgentServiceBase
    {
        public override Task<Rpc.CapabilitiesResponse> GetCapabilities(Empty request, ServerCallContext context)
        {
            var caps = new Rpc.CapabilitiesResponse { ProtocolMajor = 1, ProtocolMinor = WebsiteHttp01Binding.ProtocolMinor };
            caps.Capabilities.AddRange([WebsitePublicationBinding.Capability, WebsiteCertificateStageBinding.Capability,
                WebsiteTlsPublicationBinding.Capability, WebsiteHttp01Binding.Capability]);
            return Task.FromResult(caps);
        }
    }

    [SupportedOSPlatform("linux")]
    private sealed class Http01Resolver(WebsiteHttp01Host host) : IWebsitePublicationHostResolver
    {
        public WebsitePublicationRpcHost? CurrentHost => null;
        public WebsiteHttp01Host Http01 => host;
    }

    [SupportedOSPlatform("linux")]
    internal static async Task VerifyHttp01Async(StaticSiteRuntimePlan plan, Guid site, string[] names,
        IWebsiteAcmeClient acme, Func<CancellationToken, Task> checkConfig, CancellationToken token)
    {
        var binding = WebsiteRuntimeBinding.Create("whaledeck.sites", "whaledeck.files.sites", new string('a', 64),
            plan.TopologySha256, plan.Bindings.Select(b => b.Host).ToArray());
        var policy = new WebsitePublicationPolicy(binding, [], true);
        var options = new DbContextOptionsBuilder<PlatformDbContext>()
            .UseNpgsql("Host=/run/acme-pg;Database=wd_acme;Username=wd_acme;Pooling=false",
                config => config.EnableRetryOnFailure(2)).Options;
        var actor = new TerminalActor("owner", null, [], BffSessionValidation.Binding(new string('c', 64)), "http01", null);
        static Task Allowed(CancellationToken ct) { ct.ThrowIfCancellationRequested(); return Task.CompletedTask; }
        await using var db = new PlatformDbContext(options);
        await db.Database.MigrateAsync(token);
        var drafts = new WebsiteDraftRepository(db, TimeProvider.System);
        var publication = new WebsitePublicationRepository(db, TimeProvider.System);
        long version = 0;
        foreach (var definition in plan.HostConfiguration.Sites)
        {
            var write = WebsiteDraftWrite.Create(actor, Guid.NewGuid(), "Create", 0, definition.Hostnames[0], binding.ContentRootId, definition);
            await drafts.WriteAsync(write, [], Allowed, token);
            var command = WebsitePublicationCommand.Create(actor, Guid.NewGuid(), definition.Id, 1, 0, version++, "Publish", binding);
            var queued = await publication.EnqueueAsync(command, [], Allowed, token);
            var lease = await publication.StartAsync(actor, queued.Id, queued.Version, Allowed, token);
            var intent = lease.Intent;
            // Explicit receipt fixture. The separate Nginx container is already running the same include.
            await publication.FinishAsync(actor, intent.Id, lease.Token, new(intent.Id, intent.RuntimeInstanceId,
                intent.PreviousGeneration, intent.TargetGeneration, intent.TopologySha256, "Applied"), Allowed, token);
        }
        Assert.Equal(plan.Generation, (await db.WebsitePublicationHosts.AsNoTracking().SingleAsync(token)).Generation);
        var registrationCurrent = true;
        var checks = 0;
        var opened = 0;
        var host = new WebsiteHttp01Host(policy, async (candidate, ct) =>
        {
            if (!Volatile.Read(ref registrationCurrent)) throw new InvalidOperationException("registration changed");
            Assert.Equal(plan.Generation, candidate.Generation);
            await checkConfig(ct);
            Interlocked.Increment(ref checks);
        }, (candidate, id, authorize) =>
        {
            Assert.Equal(site, id);
            Interlocked.Increment(ref opened);
            return new SiteAcmeHttpPublisher("/runtime", candidate, id, authorize);
        }, TimeProvider.System);
        const string keyFile = "/tmp/qa-rpc.key";
        const string socket = "/tmp/qa-rpc.sock";
        await File.WriteAllBytesAsync(keyFile, RandomNumberGenerator.GetBytes(32), token);
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.Configuration["Agent:SocketPath"] = socket;
        builder.Configuration["Agent:CapabilityKeyFile"] = keyFile;
        builder.Configuration["Agent:AllowedPeerGid"] = Environment.GetEnvironmentVariable("WHALEDECK_HTTP01_PEER_GID");
        builder.WebHost.ConfigureKestrel(k => k.ListenUnixSocket(socket, l => l.Protocols = HttpProtocols.Http2));
        builder.Services.AddGrpc(g =>
        {
            g.Interceptors.Add<CapabilityInterceptor>();
            g.Interceptors.Add<AgentErrorInterceptor>();
        }).AddServiceOptions<WebsitePublicationGrpcService>(g =>
        {
            g.MaxReceiveMessageSize = WebsiteCertificateStageBinding.MaximumRequestBytes;
            g.MaxSendMessageSize = WebsitePublicationBinding.MaximumReplyBytes;
        });
        builder.Services.AddSingleton<IWebsitePublicationHostResolver>(new Http01Resolver(host));
        builder.Services.AddSingleton<PeerCredentialPolicy>();
        builder.Services.AddSingleton<CapabilityValidator>();
        builder.Services.AddSingleton(new Http01Capabilities());
        await using var app = builder.Build();
        app.UseMiddleware<PeerCredentialGuard>();
        app.MapGrpcService<Http01Capabilities>();
        app.MapGrpcService<WebsitePublicationGrpcService>();
        await app.StartAsync(token);
        using var gateway = new AgentGateway(app.Configuration);
        var protection = new EphemeralDataProtectionProvider();
        await using var fixture = await Fixture.Start(certificateDatabase: options, orderProtection: protection, acme: acme, gateway: gateway);
        fixture.Backend.AcmePolicy = policy;
        using var client = await fixture.Client();
        var csrf = await Csrf(client);
        const string path = "/api/v1/websites/certificates/acme";
        var id = Guid.NewGuid();
        var cert = Guid.NewGuid();
        async Task<HttpResponseMessage> Post(string action, object body, HttpStatusCode expected = HttpStatusCode.OK)
        {
            var uri = action == "directory" ? path + "/directory" : $"{path}/{id:D}/{action}";
            using var request = Write(client, HttpMethod.Post, uri, csrf, JsonContent.Create(body), id);
            var response = await client.SendAsync(request, token);
            Assert.Equal(expected, response.StatusCode);
            return response;
        }
        var confirmation = new { confirmed = true };
        using var readTerms = await Post("directory", confirmation);
        var terms = (await readTerms.Content.ReadFromJsonAsync<WebsiteAcmeDirectory>(token))!;
        var body = new { siteId = site, publishedVersion = 1, certificateId = cert, expectedVersion = 0,
            domains = names, acceptedTerms = terms.Terms, confirmed = true };
        using var notConfirmed = await Post("submit", body with { confirmed = false }, HttpStatusCode.BadRequest);
        using var wrongVersion = await Post("submit", body with { publishedVersion = 2 }, HttpStatusCode.Conflict);
        using var wrongDomain = await Post("submit", body with { domains = ["not-published.whaledeck.test"] }, HttpStatusCode.Conflict);
        Assert.Equal(0, await db.Set<WhaleDeck.Domain.Entities.WebsiteAcmeOrderRecord>().CountAsync(token));
        using var incomplete = await Post("submit", body, HttpStatusCode.Conflict);
        using var replay = await Post("submit", body);
        var receipt = (await replay.Content.ReadFromJsonAsync<WebsiteAcmeOrderView>(token))!;
        Assert.Equal("ReceiptPending", receipt.State);
        Assert.NotNull(receipt.CloseAfterUtc);
        Assert.DoesNotContain("localhost", await replay.Content.ReadAsStringAsync(token), StringComparison.Ordinal);
        using var beforeReview = await Post("verify", confirmation, HttpStatusCode.Conflict);
        using var invalidReview = await Post("review", new { confirmed = false }, HttpStatusCode.BadRequest);
        using var invalidUrl = await Post("review", new { confirmed = true, url = "https://example.test/" }, HttpStatusCode.BadRequest);
        var close = new { certificateId = cert, expectedState = "ReceiptPending", confirmed = true };
        using var early = await Post("close", close, HttpStatusCode.Conflict);
        using var refused = await Post("close", close with { confirmed = false }, HttpStatusCode.BadRequest);
        using var reviewed = await Post("review", confirmation);
        Assert.Equal("Ordered", (await reviewed.Content.ReadFromJsonAsync<WebsiteAcmeOrderView>(token))!.State);
        using var replayReview = await Post("review", confirmation);
        using var late = await Post("close", close, HttpStatusCode.Conflict);
        Assert.Equal(0, opened);
        var otherId = Guid.NewGuid();
        using (var duplicate = Write(client, HttpMethod.Post, $"{path}/{otherId:D}/submit", csrf,
            JsonContent.Create(body with { certificateId = Guid.NewGuid() }), otherId))
            Assert.Equal(HttpStatusCode.Conflict, (await client.SendAsync(duplicate, token)).StatusCode);
        Assert.Equal(1, await db.Set<WhaleDeck.Domain.Entities.WebsiteAcmeOrderRecord>().CountAsync(token));
        using var missingConsent = await Post("verify", new { confirmed = false }, HttpStatusCode.BadRequest);
        using var queuedVerification = await Post("verify", confirmation, HttpStatusCode.Accepted);
        Assert.Equal("Queued", (await queuedVerification.Content.ReadFromJsonAsync<WebsiteAcmeOrderView>(token))!.State);
        using var queuedReplay = await Post("verify", confirmation, HttpStatusCode.Accepted);
        using var duplicateSync = await Post("complete", confirmation, HttpStatusCode.Conflict);
        Assert.Equal(0, opened);
        var queuedRow = await db.Set<WhaleDeck.Domain.Entities.WebsiteAcmeOrderRecord>().AsNoTracking().SingleAsync(token);
        Assert.NotNull(queuedRow.ProtectedVerification);
        Assert.DoesNotContain(fixture.LastLoginKey!, System.Text.Encoding.UTF8.GetString(queuedRow.ProtectedVerification));
        async Task<string> State()
        {
            var page = await client.GetFromJsonAsync<WebsiteAcmePage>(path, token);
            return Assert.Single(page!.Items).State;
        }
        fixture.Directory.Administrator = false;
        await using (var scope = fixture.Scopes.CreateAsyncScope())
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                scope.ServiceProvider.GetRequiredService<WebsiteAcmeIssuance>().ProcessNextAsync(token));
        fixture.Directory.Administrator = true;
        Assert.Equal("VerificationFailed", await State());
        Assert.Equal(0, opened);
        // A second session for the same owner cannot keep a logged-out approval alive.
        using (var otherLogin = await fixture.Client())
        using (var verify = Write(otherLogin, HttpMethod.Post, $"{path}/{id:D}/verify", await Csrf(otherLogin),
            JsonContent.Create(confirmation), id))
        {
            Assert.Equal(HttpStatusCode.Accepted, (await otherLogin.SendAsync(verify, token)).StatusCode);
            await fixture.Logout();
        }
        await using (var scope = fixture.Scopes.CreateAsyncScope())
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                scope.ServiceProvider.GetRequiredService<WebsiteAcmeIssuance>().ProcessNextAsync(token));
        Assert.Equal("VerificationFailed", await State());
        Assert.Equal(0, opened);
        using var retry = await Post("verify", confirmation, HttpStatusCode.Accepted);
        await using (var first = fixture.Scopes.CreateAsyncScope())
        await using (var second = fixture.Scopes.CreateAsyncScope())
        {
            var a = first.ServiceProvider.GetRequiredService<IWebsiteAcmeOrders>();
            var b = second.ServiceProvider.GetRequiredService<IWebsiteAcmeOrders>();
            var claims = await Task.WhenAll(a.ClaimAsync(token), b.ClaimAsync(token));
            var job = Assert.Single(claims.OfType<WebsiteAcmeVerification>());
            Assert.Equal("Verifying", await State());
            await a.FinishAttemptAsync(job, true, token);
            Assert.Equal("Queued", await State());
            var resumed = Assert.IsType<WebsiteAcmeVerification>(await b.ClaimAsync(token));
            Assert.NotEqual(job.Lease, resumed.Lease);
            await a.FinishAttemptAsync(job, false, token);
            Assert.Equal("Verifying", await State());
            await b.FinishAttemptAsync(resumed, true, token);
        }
        using var processor = new WhaleDeck.Api.Sites.WebsiteAcmeBackgroundService(fixture.Scopes, new(true),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<WhaleDeck.Api.Sites.WebsiteAcmeBackgroundService>.Instance);
        await processor.StartAsync(token);
        string state;
        do
        {
            await Task.Delay(250, token);
            state = await State();
        } while (state is "Queued" or "Verifying");
        await processor.StopAsync(token);
        Assert.Equal("Issued", state);
        Assert.Null((await db.Set<WhaleDeck.Domain.Entities.WebsiteAcmeOrderRecord>().AsNoTracking().SingleAsync(token)).ProtectedVerification);
        using var issued = await Post("verify", confirmation);
        Assert.Equal("Issued", (await issued.Content.ReadFromJsonAsync<WebsiteAcmeOrderView>(token))!.State);
        Assert.Equal(2, opened);
        Assert.True(checks >= 6);
        using var completed = await Post("complete", confirmation);
        Assert.Equal(2, opened);
        using var saved = await Post("store", new { certificateId = cert, expectedVersion = 0, displayName = "测试签发", confirmed = true });
        var result = (await saved.Content.ReadFromJsonAsync<WebsiteCertificateResult>(token))!;
        Assert.Equal(cert, result.Certificate.Id);
        Assert.Equal(names, result.Certificate.Information.DnsNames);
        Assert.Equal("Acme", result.Certificate.Origin);
        Assert.Equal(plan.Generation, (await db.WebsitePublicationHosts.AsNoTracking().SingleAsync(token)).Generation);
        // A short-lived Pebble profile reaches the real renewal window during the stale path test.
        var preference = new { certificateId = cert, certificateVersion = 1, revision = 0, enabled = true, confirmed = true };
        using var unsigned = await Post("renewal", preference with { confirmed = false }, HttpStatusCode.BadRequest);
        using var wrongCertificate = await Post("renewal", preference with { certificateId = Guid.NewGuid() }, HttpStatusCode.Conflict);
        using var wrongSource = await Post("renewal", preference with { certificateVersion = 2 }, HttpStatusCode.Conflict);
        using var enabled = await Post("renewal", preference);
        var scheduled = (await enabled.Content.ReadFromJsonAsync<WebsiteRenewalView>(token))!;
        Assert.Equal("Scheduled", scheduled.State);
        Assert.Equal(1, scheduled.Revision);
        Assert.InRange(scheduled.DueAtUtc!.Value - DateTimeOffset.UtcNow, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(81));
        using var replayConsent = await Post("renewal", preference, HttpStatusCode.Conflict);
        await using (var fresh = fixture.Scopes.CreateAsyncScope())
            Assert.False(await fresh.ServiceProvider.GetRequiredService<WebsiteAcmeRenewals>().ProcessNextAsync(token));
        // Simulate a stopped client without renewing its lease. The server must close the path on its own.
        var testRequest = new WebsiteAcmeRequest(Guid.NewGuid(), site, 1, Guid.NewGuid(), 0, names, null);
        var orders = new WebsiteAcmeOrders(db, protection, acme, TimeProvider.System, new WebsiteCertificateKeyProtector(protection));
        var route = await orders.RouteAsync(actor, testRequest, policy, token);
        var value = new string('Y', 43);
        var challenge = new WebsiteAcmeChallenge(names[0], value, value + "." + new string('q', 43));
        using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false });
        async Task Fetch(HttpStatusCode expected)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"http://127.0.0.1:20000/.well-known/acme-challenge/{value}");
            request.Headers.Host = names[0];
            using var answer = await http.SendAsync(request, token);
            Assert.Equal(expected, answer.StatusCode);
        }
        await Assert.ThrowsAsync<RpcException>(() => gateway.OpenAsync(route with { Generation = new string('0', 64) }, challenge, token));
        await Fetch(HttpStatusCode.NotFound);
        await using (var live = await gateway.OpenAsync(route, challenge, token))
        {
            await Fetch(HttpStatusCode.OK);
            await Assert.ThrowsAsync<RpcException>(() => gateway.OpenAsync(route, challenge, token));
            await Fetch(HttpStatusCode.OK);
            Volatile.Write(ref registrationCurrent, false);
            await Assert.ThrowsAsync<RpcException>(() => ((IWebsiteHttp01Lease)live).RefreshAsync(token));
            await Fetch(HttpStatusCode.NotFound);
        }
        Volatile.Write(ref registrationCurrent, true);
        await using (var stale = await gateway.OpenAsync(route, challenge, token))
        {
            await Fetch(HttpStatusCode.OK);
            await Task.Delay(TimeSpan.FromSeconds(42), token);
            await Fetch(HttpStatusCode.NotFound);
            await Assert.ThrowsAsync<RpcException>(() => ((IWebsiteHttp01Lease)stale).RefreshAsync(token));
        }
        await using (await gateway.OpenAsync(route, challenge, token)) await Fetch(HttpStatusCode.OK);
        await Fetch(HttpStatusCode.NotFound);
        var wait = scheduled.DueAtUtc.Value - DateTimeOffset.UtcNow;
        if (wait > TimeSpan.Zero) await Task.Delay(wait + TimeSpan.FromMilliseconds(200), token);
        await using var scopeA = fixture.Scopes.CreateAsyncScope();
        await using var scopeB = fixture.Scopes.CreateAsyncScope();
        var firstStore = scopeA.ServiceProvider.GetRequiredService<IWebsiteAcmeRenewalStore>();
        var secondStore = scopeB.ServiceProvider.GetRequiredService<IWebsiteAcmeRenewalStore>();
        var due = await Task.WhenAll(firstStore.ClaimDueAsync(token), secondStore.ClaimDueAsync(token));
        var claimed = Assert.Single(due.OfType<WebsiteRenewalClaim>());
        var original = await firstStore.LoadAsync(claimed, token);
        await firstStore.EndAsync(claimed, true, token);
        var reclaimed = Assert.IsType<WebsiteRenewalClaim>(await secondStore.ClaimDueAsync(token));
        Assert.NotEqual(claimed.Lease, reclaimed.Lease);
        Assert.Equal(original.Request.Id, (await secondStore.LoadAsync(reclaimed, token)).Request.Id);
        await firstStore.EndAsync(claimed, false, token);
        await secondStore.RequireClaimAsync(reclaimed, token);
        using var disabled = await Post("renewal", preference with { enabled = false, revision = 1 });
        await Assert.ThrowsAsync<InvalidOperationException>(() => secondStore.RequireClaimAsync(reclaimed, token));
        using var staleEnable = await Post("renewal", preference, HttpStatusCode.Conflict);
        using var again = await Post("renewal", preference with { revision = 2 });
        fixture.Directory.Administrator = false;
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            scopeA.ServiceProvider.GetRequiredService<WebsiteAcmeRenewals>().ProcessNextAsync(token));
        fixture.Directory.Administrator = true;
        var paused = Assert.Single((await client.GetFromJsonAsync<WebsiteAcmePage>(path, token))!.Items);
        Assert.Equal("Paused", paused.Renewal!.State);
        Assert.Equal(4, paused.Renewal.Revision);
        Assert.Null(paused.Renewal.DueAtUtc);
        Assert.Equal(1, (await db.WebsiteCertificates.AsNoTracking().SingleAsync(token)).Version);
        using var approving = await fixture.Client();
        using (var enable = Write(approving, HttpMethod.Post, $"{path}/{id:D}/renewal", await Csrf(approving),
            JsonContent.Create(preference with { revision = 4 }), id))
        {
            using var approval = await approving.SendAsync(enable, token);
            Assert.Equal(HttpStatusCode.OK, approval.StatusCode);
            await fixture.Logout();
        }
        var before = opened;
        using var renewalWorker = new WhaleDeck.Api.Sites.WebsiteRenewalBackgroundService(fixture.Scopes, new(true),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<WhaleDeck.Api.Sites.WebsiteRenewalBackgroundService>.Instance);
        await renewalWorker.StartAsync(token);
        WhaleDeck.Domain.Entities.WebsiteAcmeRenewalRecord current;
        using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(token))
        {
            deadline.CancelAfter(TimeSpan.FromSeconds(55));
            do
            {
                await Task.Delay(250, deadline.Token);
                current = await db.Set<WhaleDeck.Domain.Entities.WebsiteAcmeRenewalRecord>().AsNoTracking().SingleAsync(deadline.Token);
            } while (current.Revision == 5);
        }
        await renewalWorker.StopAsync(token);
        Assert.Equal("Scheduled", current.State);
        Assert.Equal(6, current.Revision);
        Assert.Null(current.Lease);
        Assert.True(current.DueAtUtc > DateTimeOffset.UtcNow);
        Assert.Equal(before + 2, opened);
        var renewed = await db.WebsiteCertificates.AsNoTracking().SingleAsync(token);
        Assert.Equal(cert, renewed.Id);
        Assert.Equal(2, renewed.Version);
        Assert.Equal("测试签发", renewed.DisplayName);
        Assert.NotEqual(result.Certificate.Information.Sha256,
            System.Text.Json.JsonSerializer.Deserialize<WebsiteCertificateInformation>(renewed.InformationJson)!.Sha256);
        Assert.Equal(2, await db.WebsiteCertificateChanges.CountAsync(token));
        Assert.Equal(plan.Generation, (await db.WebsitePublicationHosts.AsNoTracking().SingleAsync(token)).Generation);
        var notices = await db.NotificationEvents.Where(r => r.SourceId == cert && r.RecipientSubject == actor.Subject)
            .Select(r => r.MessageCode).OrderBy(r => r).ToArrayAsync(token);
        Assert.Equal(["WEBSITE_RENEWAL_PAUSED", "WEBSITE_RENEWAL_SAVED"], notices);
        var history = (await client.GetFromJsonAsync<WebsiteAcmePage>(path, token))!.Items;
        Assert.Equal(2, history.Count);
        Assert.All(history, item => Assert.Equal("Stored", item.State));
        Assert.Null(history.Single(item => item.Id == id).Renewal);
        Assert.Equal("Scheduled", history.Single(item => item.Id == current.SourceOrderId).Renewal!.State);
        using var staleDisable = await Post("renewal", preference with { enabled = false, revision = 5 }, HttpStatusCode.Conflict);
        Assert.False(await scopeB.ServiceProvider.GetRequiredService<WebsiteAcmeRenewals>().ProcessNextAsync(token));
        var downgrade = await Assert.ThrowsAsync<Npgsql.PostgresException>(() =>
            db.GetService<IMigrator>().MigrateAsync("20261215112741_WebsiteAcmeReceipts", token));
        Assert.Equal("Cannot remove existing website ACME renewal preferences", downgrade.MessageText);
        // EF may already have removed newer empty tables before the renewal guard stops the downgrade.
        async Task CheckRenewalAsync()
        {
            var retained = await db.Set<WhaleDeck.Domain.Entities.WebsiteAcmeRenewalRecord>()
                .AsNoTracking().SingleAsync(token);
            Assert.Equal(current.CertificateId, retained.CertificateId);
            Assert.Equal(current.SourceOrderId, retained.SourceOrderId);
            Assert.Equal(current.CertificateVersion, retained.CertificateVersion);
            Assert.Equal(current.Revision, retained.Revision);
            Assert.Equal(current.State, retained.State);
            Assert.Equal(current.DueAtUtc, retained.DueAtUtc);
            Assert.NotNull(current.ProtectedGrant);
            Assert.NotNull(retained.ProtectedGrant);
            Assert.True(current.ProtectedGrant.AsSpan().SequenceEqual(retained.ProtectedGrant));
        }
        await CheckRenewalAsync();
        await db.Database.MigrateAsync(token);
        Assert.Empty(await db.Database.GetPendingMigrationsAsync(token));
        Assert.False(await db.Set<WhaleDeck.Domain.Entities.WebsiteAvailabilityMonitor>().AnyAsync(token));
        await CheckRenewalAsync();
        var replacePath = $"/api/v1/websites/certificates/{cert:D}/self-signed";
        using var replace = Write(client, HttpMethod.Put, replacePath, csrf, JsonContent.Create(new
        {
            displayName = "手动换证", expectedVersion = 2, names = InspectionReplacementNames, algorithm = "EcdsaP256", days = 30
        }));
        using var replacement = await client.SendAsync(replace, token);
        Assert.Equal(HttpStatusCode.OK, replacement.StatusCode);
        var stopped = await db.Set<WhaleDeck.Domain.Entities.WebsiteAcmeRenewalRecord>().AsNoTracking().SingleAsync(token);
        Assert.Equal(7, stopped.Revision);
        Assert.Equal("Disabled", stopped.State);
        Assert.Null(stopped.DueAtUtc);
        Assert.Null(stopped.ProtectedGrant);
        Assert.All((await client.GetFromJsonAsync<WebsiteAcmePage>(path, token))!.Items, item => Assert.Null(item.Renewal));
        using var oldGrant = await Post("renewal", preference with { revision = 7 }, HttpStatusCode.Conflict);
        Assert.Equal("SelfSigned", (await db.WebsiteCertificates.AsNoTracking().SingleAsync(token)).Origin);
        await app.StopAsync(token);
    }
}
