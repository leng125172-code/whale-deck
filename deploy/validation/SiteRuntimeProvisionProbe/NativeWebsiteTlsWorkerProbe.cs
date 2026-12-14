using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using WhaleDeck.Application.Models;
using WhaleDeck.Application.Sites;
using WhaleDeck.Infrastructure.Agent;
using WhaleDeck.Infrastructure.Persistence;
using WhaleDeck.Worker;

[SupportedOSPlatform("linux")]
internal static class NativeWebsiteTlsWorkerProbe
{
    internal static async Task RunAsync(IServiceProvider provider, RegisteredWebsiteRpcProbe rpc, TerminalActor actor,
        WebsitePublicationPolicy policy, Guid siteId, string root, string lab)
    {
        Require(policy.SupportsTls, "installed Agent explicitly advertises confirmed TLS");
        Require(provider.GetService<IWebsiteCertificateKeyProtector>() is null && provider.GetService<IWebsiteCertificateRuntimeSealer>() is null,
            "Worker has no API key protector or sealer registration");
        var beforeApply = rpc.ApplyCalls; var beforeStage = rpc.StageCalls;
        var keyProtector = new WebsiteCertificateKeyProtector(new EphemeralDataProtectionProvider());
        var signature = new WebsitePublicationPlanProtector(new EphemeralDataProtectionProvider());
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Agent:CapabilityKeyFile"] = rpc.CapabilityKeyFile }).Build();
        var sealer = new WebsiteCertificateRuntimeSealer(keyProtector, configuration);
        var certificateId = Guid.NewGuid(); var materials = new List<WebsiteCertificateMaterial>(); long certificateVersion = 0;
        var names = new[] { "worker-tls.example", "worker-tls-alias.example" };
        var listeners = policy.Runtime.Allocation.Where(listener => listener.Address is "127.0.0.1" or "::1").ToArray();
        var externalRequests = 0;
        try
        {
            _ = await SaveCertificate(); await Draft(); var staleConfirmation = await Prepare();
            _ = await SaveCertificate();
            await Refused(() => Confirm(staleConfirmation)); await NoIntent(staleConfirmation.Id);
            await Draft(); var staleStart = await Prepare(); var queuedStale = await Confirm(staleStart);
            _ = await SaveCertificate();
            using (var worker = Worker()) await Refused(() => worker.DispatchOnceAsync(default));
            await StillQueued(staleStart.Id); await Cancel(queuedStale);
            await Draft(); var expiresDuringSave = await Prepare();
            var changedClock = new At(DateTimeOffset.UtcNow); var checks = 0;
            await using (var scope = provider.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<PlatformDbContext>(); var auth = scope.ServiceProvider.GetRequiredService<WebsiteAuthorization>();
                var repository = new WebsitePublicationRepository(db, changedClock, keyProtector);
                await Refused(() => repository.ConfirmTlsAsync(actor, signature.Verify(expiresDuringSave.Confirmation), policy, async ct =>
                { await auth.RequireAdministratorAsync(actor, ct); if (++checks == 2) changedClock.Now = expiresDuringSave.ExpiresAtUtc; }, default));
            }
            await NoIntent(expiresDuringSave.Id);
            var expiresBeforeStart = await Prepare(); var queuedExpiry = await Confirm(expiresBeforeStart);
            await using (var scope = provider.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<PlatformDbContext>(); var auth = scope.ServiceProvider.GetRequiredService<WebsiteAuthorization>();
                await Refused(() => new WebsitePublicationRepository(db, new At(expiresBeforeStart.ExpiresAtUtc)).StartTlsAsync(actor,
                    expiresBeforeStart.Id, queuedExpiry.Version, policy, ct => auth.RequireAdministratorAsync(actor, ct), default));
            }
            await StillQueued(expiresBeforeStart.Id); await Cancel(queuedExpiry);
            Require(rpc.ApplyCalls == beforeApply && rpc.StageCalls == beforeStage, "stale and expired work refused before physical dispatch");
            var first = await Prepare();
            await using (var scope = provider.CreateAsyncScope())
            {
                var auth = scope.ServiceProvider.GetRequiredService<WebsiteAuthorization>();
                var legacy = new WebsitePublicationPlanning(auth, new WebsitePublicationRepository(scope.ServiceProvider.GetRequiredService<PlatformDbContext>(), TimeProvider.System, keyProtector),
                    signature, new(policy.Runtime, policy.ProtectedListeners));
                await Refused(() => legacy.ConfirmAsync(actor, first.Confirmation, true, default));
            }
            await NoIntent(first.Id);
            _ = await Confirm(first);
            using (var worker = Worker()) { await worker.StartAsync(default); await Wait(first.Id, "Applied"); await worker.StopAsync(default); }
            var firstGeneration = await Generation(first.Id); var firstMaterial = materials[^1];
            await Https(firstMaterial, firstGeneration, SslProtocols.Tls12); await Https(firstMaterial, firstGeneration, SslProtocols.Tls13);
            Require(rpc.ApplyCalls == beforeApply + 1 && rpc.StageCalls == beforeStage + 1, "actual Worker staged and applied first TLS exactly once");
            _ = await Confirm(first);
            using (var worker = Worker()) Require(await worker.DispatchOnceAsync(default) is null, "settled TLS work not dispatched again");
            Require(rpc.ApplyCalls == beforeApply + 1 && rpc.StageCalls == beforeStage + 1, "TLS confirmation replay made no Root call");
            var secondMaterial = await SaveCertificate(); await Draft(); var second = await Prepare(); _ = await Confirm(second);
            rpc.AbortNextApplyReply();
            using (var worker = Worker())
            {
                await worker.StartAsync(default); await rpc.AbortedResponse.WaitAsync(TimeSpan.FromSeconds(45)); await worker.StopAsync(default);
            }
            await using (var scope = provider.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<PlatformDbContext>(); var intent = await db.WebsitePublicationIntents.AsNoTracking().SingleAsync(row => row.Id == second.Id);
                Require(intent.State == "Executing" && (await db.WebsitePublicationHosts.AsNoTracking().SingleAsync()).ActiveIntentId == second.Id,
                    "lost TLS reply kept SQL fence");
            }
            var secondGeneration = await Generation(second.Id); await Https(secondMaterial, secondGeneration, SslProtocols.Tls13);
            var stable = Stamp(root); var appliedCalls = rpc.ApplyCalls; var stageCalls = rpc.StageCalls;
            _ = await SaveCertificate(); // A later certificate revision must not force re-delivery of an already committed Root operation.
            using (var fresh = Worker()) { await fresh.StartAsync(default); await Wait(second.Id, "Applied"); await fresh.StopAsync(default); }
            Require(appliedCalls == rpc.ApplyCalls && stageCalls == rpc.StageCalls && stable == Stamp(root), "fresh TLS Worker only inspected the original receipt");
            await Https(secondMaterial, secondGeneration, SslProtocols.Tls12);
            var unpublish = await Prepare("Unpublish"); _ = await Confirm(unpublish);
            using (var worker = Worker()) { await worker.StartAsync(default); await Wait(unpublish.Id, "Applied"); await worker.StopAsync(default); }
            Require(rpc.ApplyCalls == beforeApply + 3 && rpc.StageCalls == beforeStage + 2, "last TLS site unpublishes without key delivery");
            await using (var scope = provider.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<PlatformDbContext>();
                Require(!(await db.WebsitePublishedSites.AsNoTracking().SingleAsync(row => row.SiteId == siteId)).IsActive &&
                    (await db.WebsitePublicationHosts.AsNoTracking().SingleAsync()).ActiveIntentId is null, "TLS stopped and host fence released");
            }
            await Stopped(secondMaterial);
            File.WriteAllText(Path.Combine(lab, "tls-worker-scenarios.json"), JsonSerializer.Serialize(new
            {
                passed = true, actualConfirmedSqlBackgroundWorkerUdsNginxTlsSql = true, workerApiProtectionProviderAbsent = true,
                staleConfirmAndStartAndLateExpiryRefusedBeforeRoot = true, controlledExpiryClock = true,
                tls12AndTls13ExternalRequests = externalRequests, physicalTlsApplyCalls = rpc.ApplyCalls - beforeApply,
                physicalCertificateStageCalls = rpc.StageCalls - beforeStage, tlsConfirmationReplayNoPhysicalWork = true,
                actualTlsReplyLostAfterRootCommit = true, freshTlsWorkerOnlyInspectedOriginalReceipt = true,
                latestCertificateReplacementDidNotForceKeyRedelivery = true, lastTlsSiteUnpublishedWithoutKeyDelivery = true,
                noAuthentikLoginPublicApiUiOrInstalledReleaseAccepted = true
            }));
        }
        finally { foreach (var material in materials) material.Dispose(); }

        WebsitePublicationWorker Worker() => new(provider.GetRequiredService<IServiceScopeFactory>(), NullLogger<WebsitePublicationWorker>.Instance);
        async Task<WebsiteCertificateMaterial> SaveCertificate()
        {
            var material = WebsiteCertificateMaterial.CreateSelfSigned(names, WebsiteCertificateKeyAlgorithm.EcdsaP256, 1, TimeProvider.System); materials.Add(material);
            var pem = material.ExportCertificateChainPem(); var info = JsonSerializer.Serialize(material.Information); var digest = WebsiteDraftWrite.Hash(pem + "\n" + info);
            var bytes = material.ExportPkcs8PrivateKey(); byte[] protectedKey;
            try { protectedKey = keyProtector.Protect(new(actor.Subject, certificateId, certificateVersion + 1, digest), bytes); }
            finally { CryptographicOperations.ZeroMemory(bytes); }
            await using var scope = provider.CreateAsyncScope(); var auth = scope.ServiceProvider.GetRequiredService<WebsiteAuthorization>();
            await new WebsiteCertificateRepository(scope.ServiceProvider.GetRequiredService<PlatformDbContext>(), keyProtector, TimeProvider.System).WriteAsync(
                new(actor.Subject, actor.LoginBinding!, actor.TraceId, Guid.NewGuid(), certificateId, certificateVersion, "Save", new('c', 64),
                    "实际 Worker TLS", "SelfSigned", pem, info, digest, protectedKey), ct => auth.RequireAdministratorAsync(actor, ct), default);
            certificateVersion++; return material;
        }
        async Task Draft()
        {
            await using var scope = provider.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<PlatformDbContext>();
            var auth = scope.ServiceProvider.GetRequiredService<WebsiteAuthorization>(); var current = await db.WebsiteDrafts.AsNoTracking().SingleAsync(row => row.Id == siteId);
            await new WebsiteDraftRepository(db, TimeProvider.System, keyProtector).WriteAsync(WebsiteDraftWrite.Create(actor, Guid.NewGuid(), "Replace", current.Version,
                "实际 Worker TLS", policy.Runtime.ContentRootId, new(siteId, listeners, names), new(certificateId, certificateVersion, listeners)), policy.ProtectedListeners,
                ct => auth.RequireAdministratorAsync(actor, ct), default);
        }
        async Task<WebsitePublicationPlanView> Prepare(string action = "Publish")
        {
            await using var scope = provider.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<PlatformDbContext>();
            var auth = scope.ServiceProvider.GetRequiredService<WebsiteAuthorization>(); var draft = await db.WebsiteDrafts.AsNoTracking().SingleAsync(row => row.Id == siteId);
            var published = await db.WebsitePublishedSites.AsNoTracking().SingleAsync(row => row.SiteId == siteId); var host = await db.WebsitePublicationHosts.AsNoTracking().SingleAsync();
            return await new WebsitePublicationPlanning(auth, new WebsitePublicationRepository(db, TimeProvider.System, keyProtector, sealer), signature, policy)
                .PrepareAsync(actor, Guid.NewGuid(), siteId, draft.Version, published.Version, host.PublishedVersion, action, default);
        }
        async Task<WebsitePublicationView> Confirm(WebsitePublicationPlanView plan)
        {
            await using var scope = provider.CreateAsyncScope(); var auth = scope.ServiceProvider.GetRequiredService<WebsiteAuthorization>();
            return await new WebsitePublicationPlanning(auth, new WebsitePublicationRepository(scope.ServiceProvider.GetRequiredService<PlatformDbContext>(), TimeProvider.System, keyProtector), signature, policy)
                .ConfirmAsync(actor, plan.Confirmation, true, default);
        }
        async Task Cancel(WebsitePublicationView queued)
        {
            await using var scope = provider.CreateAsyncScope(); var auth = scope.ServiceProvider.GetRequiredService<WebsiteAuthorization>();
            await scope.ServiceProvider.GetRequiredService<IWebsitePublicationRepository>().CancelQueuedAsync(actor, queued.Id, queued.Version, ct => auth.RequireAdministratorAsync(actor, ct), default);
        }
        async Task NoIntent(Guid id)
        {
            await using var scope = provider.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<PlatformDbContext>();
            Require(!await db.WebsitePublicationIntents.AsNoTracking().AnyAsync(row => row.Id == id) && !await db.OperationJobs.AsNoTracking().AnyAsync(row => row.Id == id), "rejected confirmation left no work");
        }
        async Task StillQueued(Guid id)
        {
            await using var scope = provider.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<PlatformDbContext>();
            var intent = await db.WebsitePublicationIntents.AsNoTracking().SingleAsync(row => row.Id == id);
            Require(intent.State == "Queued" && intent.RootStartedAtUtc is null, "rejected start did not acquire a Root lease");
        }
        async Task Wait(Guid id, string state)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
            while (true)
            {
                await using var scope = provider.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<PlatformDbContext>();
                if (await db.WebsitePublicationIntents.AsNoTracking().AnyAsync(row => row.Id == id && row.State == state, timeout.Token)) return;
                await Task.Delay(100, timeout.Token);
            }
        }
        async Task<string> Generation(Guid id)
        { await using var scope = provider.CreateAsyncScope(); return (await scope.ServiceProvider.GetRequiredService<PlatformDbContext>().WebsitePublicationIntents.AsNoTracking().SingleAsync(row => row.Id == id)).TargetGeneration; }
        async Task Https(WebsiteCertificateMaterial material, string generation, SslProtocols protocol)
        {
            using var client = Client(material, protocol);
            using var response = await client.GetAsync("https://worker-tls.example/");
            Require(response.StatusCode == HttpStatusCode.OK && response.Headers.GetValues("X-WhaleDeck-Site-Generation").Single() == generation &&
                (await response.Content.ReadAsStringAsync()).Contains("synthetic-site-one", StringComparison.Ordinal), "actual pinned HTTPS content and generation"); externalRequests++;
        }
        HttpClient Client(WebsiteCertificateMaterial material, SslProtocols protocol)
        {
            var handler = new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false };
            handler.ConnectCallback = async (_, ct) =>
            {
                var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
                try { await socket.ConnectAsync(IPAddress.Loopback, listeners.Single(listener => listener.Address == "127.0.0.1").Port, ct); return new NetworkStream(socket, ownsSocket: true); }
                catch { socket.Dispose(); throw; }
            };
            handler.SslOptions = new SslClientAuthenticationOptions { EnabledSslProtocols = protocol,
                CertificateChainPolicy = new X509ChainPolicy { RevocationMode = X509RevocationMode.NoCheck, DisableCertificateDownloads = true },
                RemoteCertificateValidationCallback = (_, cert, _, errors) => cert is not null &&
                    (errors & ~SslPolicyErrors.RemoteCertificateChainErrors) == SslPolicyErrors.None &&
                    cert.GetCertHashString(HashAlgorithmName.SHA256).Equals(material.Information.Sha256, StringComparison.OrdinalIgnoreCase) };
            return new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(5) };
        }
        async Task Stopped(WebsiteCertificateMaterial material)
        {
            for (var attempt = 0; attempt < 20; attempt++)
            {
                using var client = Client(material, SslProtocols.Tls13);
                try
                {
                    using var response = await client.GetAsync("https://worker-tls.example/");
                    if (response.StatusCode != HttpStatusCode.OK || !(await response.Content.ReadAsStringAsync()).Contains("synthetic-site-one", StringComparison.Ordinal)) return;
                }
                catch (HttpRequestException) { return; }
                await Task.Delay(100);
            }
            throw new InvalidOperationException("The stopped TLS site still serves its original content.");
        }

    }
    private static string Stamp(string root) => string.Join('|', Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal)
        .Select(path => Path.GetRelativePath(root, path) + ":" + Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path)))));
    private static async Task Refused(Func<Task> action)
    { try { await action(); } catch (Exception error) when (error is InvalidOperationException or UnauthorizedAccessException) { return; } throw new InvalidOperationException("Expected TLS work refusal."); }
    private sealed class At(DateTimeOffset now) : TimeProvider { internal DateTimeOffset Now { get; set; } = now; public override DateTimeOffset GetUtcNow() => Now; }
    private static void Require(bool valid, string detail) { if (!valid) throw new InvalidOperationException("Actual TLS Worker proof failed: " + detail); }
}
