using System.Globalization;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text.Json;
using Grpc.Core;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using WhaleDeck.Agent.Services;
using WhaleDeck.Application.Models;
using WhaleDeck.Application.Services;
using WhaleDeck.Application.Sites;
using WhaleDeck.Domain.Entities;
using WhaleDeck.Infrastructure.Agent;
using WhaleDeck.Infrastructure.Identity;
using WhaleDeck.Infrastructure.Persistence;

[SupportedOSPlatform("linux")]
internal static class NativeWebsiteCertificateStageProbe
{
    internal static async Task RunAsync(IServiceProvider provider, RegisteredWebsiteRpcProbe rpc, TerminalActor actor,
        WebsitePublicationPolicy policy, Guid siteId, string root, string lab, MemoryBffSessionStorage sessions, Action<bool> setAdministrator)
    {
        var before = PublicFiles(root); var applies = rpc.ApplyCalls;
        var protector = new WebsiteCertificateKeyProtector(new EphemeralDataProtectionProvider());
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            { ["Agent:CapabilityKeyFile"] = rpc.CapabilityKeyFile }).Build();
        var sealer = new WebsiteCertificateRuntimeSealer(protector, configuration);
        using var material = WebsiteCertificateMaterial.CreateSelfSigned(["worker-tls.example"], WebsiteCertificateKeyAlgorithm.EcdsaP256, 1, TimeProvider.System);
        var certificateId = Guid.NewGuid(); var chain = material.ExportCertificateChainPem(); var information = JsonSerializer.Serialize(material.Information);
        var digest = WebsiteDraftWrite.Hash(chain + "\n" + information); var key = material.ExportPkcs8PrivateKey(); byte[] protectedKey;
        try { protectedKey = protector.Protect(new(actor.Subject, certificateId, 1, digest), key); }
        finally { CryptographicOperations.ZeroMemory(key); }
        var tlsListeners = policy.Runtime.Allocation.Where(listener => listener.Address is "127.0.0.1" or "::1").ToArray();
        WebsitePublicationPlan prepared; WebsiteDraftWriteResult draft; WebsitePublicationSite[] previous;
        long draftExpected; long publishedExpected; long hostExpected;
        await using (var scope = provider.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PlatformDbContext>();
            draftExpected = (await db.WebsiteDrafts.AsNoTracking().SingleAsync(row => row.Id == siteId)).Version;
            publishedExpected = (await db.WebsitePublishedSites.AsNoTracking().SingleAsync(row => row.SiteId == siteId)).Version;
            hostExpected = (await db.WebsitePublicationHosts.AsNoTracking().SingleAsync()).PublishedVersion;
        }
        var authorization = 0;
        Task Allow(CancellationToken token) { token.ThrowIfCancellationRequested(); authorization++; return Task.CompletedTask; }
        await using (var scope = provider.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PlatformDbContext>();
            await new WebsiteCertificateRepository(db, protector, TimeProvider.System).WriteAsync(new(actor.Subject, actor.LoginBinding!, actor.TraceId,
                Guid.NewGuid(), certificateId, 0, "Save", new('c', 64), "TLS 传递测试", "SelfSigned", chain, information, digest, protectedKey), Allow, default);
            draft = await new WebsiteDraftRepository(db, TimeProvider.System, protector).WriteAsync(WebsiteDraftWrite.Create(actor, Guid.NewGuid(), "Replace", draftExpected,
                "TLS 传递测试", policy.Runtime.ContentRootId, new(siteId, tlsListeners, ["worker-tls.example"]), new(certificateId, 1, tlsListeners)), [], Allow, default);
            var rows = await (from published in db.WebsitePublishedSites.AsNoTracking()
                join revisionRow in db.WebsiteDraftRevisions.AsNoTracking() on published.DraftRevisionId equals revisionRow.Id
                where published.IsActive orderby published.SiteId select revisionRow).ToArrayAsync();
            previous = rows.Select(row => new WebsitePublicationSite(row.Id, WebsiteDraftWrite.ReadSnapshot(row.SnapshotJson, row.SnapshotSha256))).ToArray();
            var command = WebsitePublicationCommand.Create(actor, Guid.NewGuid(), siteId, draft.Draft.Version, publishedExpected, hostExpected, "Publish", policy.Runtime);
            var repo = new WebsitePublicationRepository(db, TimeProvider.System, protector, sealer);
            prepared = await repo.PrepareAsync(command, [], Allow, default);
            try
            {
                await repo.ConfirmAsync(actor, new(prepared.Id, actor.Subject, actor.LoginBinding!, prepared.PlanSha256, prepared.ExpiresAtUtc), policy.Runtime, [], Allow, default);
                throw new InvalidOperationException("TLS confirmation must remain unavailable.");
            }
            catch (InvalidOperationException error) when (error.Message == "WEBSITE_HTTPS_PUBLICATION_UNAVAILABLE") { }
            Require(!await db.WebsitePublicationIntents.AnyAsync(row => row.Id == prepared.Id), "refused confirmation left no intent");
        }
        Require(before == PublicFiles(root), "preparation did not change the running host");
        // Retain a separate controlled lifecycle for private-transfer authority and transport guards.
        await using (var scope = provider.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PlatformDbContext>();
            await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
            {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync();
            var approval = WebsitePublicationApproval.Read(prepared); var now = Now();
            var target = previous.Where(site => site.Draft.SiteId != siteId).Append(new(draft.RevisionId, draft.Draft)).ToArray();
            var intent = new WebsitePublicationIntent { Id = prepared.Id, SiteId = siteId, DraftRevisionId = draft.RevisionId,
                IdempotencyKey = prepared.IdempotencyKey, ActorSubject = actor.Subject, LoginBinding = actor.LoginBinding!, TraceId = actor.TraceId,
                Action = "Publish", RequestSha256 = prepared.RequestSha256, HostResourceId = policy.Runtime.HostResourceId,
                ContentRootId = policy.Runtime.ContentRootId, RuntimeInstanceId = policy.Runtime.InstanceId, TopologySha256 = policy.Runtime.TopologySha256,
                ExpectedHostVersion = hostExpected, ExpectedPublishedVersion = publishedExpected, PreviousGeneration = approval.PreviousGeneration, TargetGeneration = approval.TargetGeneration,
                AllocationJson = JsonSerializer.Serialize(policy.Runtime.Allocation, WebsitePublicationData.Json), BeforeJson = WebsitePublicationData.Serialize(previous),
                BeforeSha256 = approval.BeforeSha256, TargetJson = WebsitePublicationData.Serialize(target), TargetSha256 = approval.TargetSha256, CreatedAtUtc = now };
            var job = new OperationJob { Id = intent.Id, JobType = "websites.publish", ActorSubject = actor.Subject, ResourceId = siteId,
                IdempotencyKey = intent.IdempotencyKey.ToString("D"), Phase = "AwaitingWebsitePublication", CreatedAtUtc = now };
            db.WebsitePublicationIntents.Add(intent); db.OperationJobs.Add(job);
            db.WebsitePublicationEvents.Add(new() { IntentId = intent.Id, Sequence = intent.Version, State = intent.State,
                MessageCode = "WEBSITE_PUBLICATION_QUEUED", RequestSha256 = intent.RequestSha256, CreatedAtUtc = now });
            db.OperationJobEvents.Add(new() { JobId = job.Id, Sequence = intent.Version + 1, State = job.State, Phase = job.Phase,
                MessageCode = "WEBSITE_PUBLICATION_QUEUED", OccurredAtUtc = now });
            var plan = await db.WebsitePublicationPlans.SingleAsync(row => row.Id == prepared.Id); plan.State = "Registered"; plan.SettledAtUtc = now;
            var host = await db.WebsitePublicationHosts.SingleAsync(); host.ActiveIntentId = intent.Id; host.Version++;
            await db.SaveChangesAsync(); await transaction.CommitAsync();
            });
        }
        WebsitePublicationLease? lease = null;
        await using (var scope = provider.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PlatformDbContext>();
            await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
            {
                db.ChangeTracker.Clear();
                await using var transaction = await db.Database.BeginTransactionAsync();
                var intent = await db.WebsitePublicationIntents.SingleAsync(row => row.Id == prepared.Id);
                var job = await db.OperationJobs.SingleAsync(row => row.Id == prepared.Id);
                var now = Now(); var token = Guid.NewGuid();
                intent.State = "Executing"; intent.Version++; intent.LeaseToken = token; intent.RootStartedAtUtc = now;
                intent.LeaseExpiresAtUtc = now.AddSeconds(90); job.State = "Running"; job.StartedAtUtc = now;
                job.AgentOperationId = intent.Id; job.Phase = "ApplyingWebsitePublication"; job.Version++;
                db.WebsitePublicationEvents.Add(new() { IntentId = intent.Id, Sequence = intent.Version, State = intent.State,
                    MessageCode = "WEBSITE_PUBLICATION_EXECUTING", RequestSha256 = intent.RequestSha256, CreatedAtUtc = now });
                db.OperationJobEvents.Add(new() { JobId = job.Id, Sequence = intent.Version + 1, State = job.State, Phase = job.Phase,
                    MessageCode = "WEBSITE_PUBLICATION_EXECUTING", OccurredAtUtc = now });
                await db.SaveChangesAsync(); await transaction.CommitAsync();
                lease = new(intent, token, draft.Draft.Version);
            });
        }
        if (lease is null) throw new InvalidOperationException("Synthetic TLS execution lease was not persisted.");
        async Task<WebsiteCertificateStageReceipt> Stage()
        { await using var scope = provider.CreateAsyncScope(); return await scope.ServiceProvider.GetRequiredService<WebsitePublicationCertificateStaging>().StageAsync(actor, prepared.Id, lease.Token, policy, default); }
        var filesBeforeRefusals = AllFiles(root);
        setAdministrator(false); await Denied(Stage); setAdministrator(true);
        await sessions.RemoveAsync(actor.LoginBinding!, null, default); await Denied(Stage);
        Require(await sessions.CreateAsync(actor.LoginBinding!, actor.Subject, new byte[] { 1 }, DateTimeOffset.UtcNow.AddHours(1), default), "restore owned synthetic session");
        await using (var scope = provider.CreateAsyncScope())
        {
            var source = scope.ServiceProvider.GetRequiredService<IWebsitePublicationCertificateSource>();
            await Denied(() => source.ReadCertificateStageAsync(actor, prepared.Id, Guid.NewGuid(), policy, Allow, default));
            var other = WebsiteRuntimeBinding.Create(policy.Runtime.HostResourceId, policy.Runtime.ContentRootId, new('b', 64), policy.Runtime.TopologySha256, policy.Runtime.Allocation);
            await Denied(() => source.ReadCertificateStageAsync(actor, prepared.Id, lease.Token, new(other, []), Allow, default));
        }
        Require(before == PublicFiles(root) && filesBeforeRefusals == AllFiles(root), "authority and binding refusals wrote no files");
        var stored = await Stage(); Require(stored.State == "Stored", "SQL Worker UDS Agent stored the encrypted certificate");
        Require((await Stage()).State == "Present", "identical retry preserved the original revision");
        WebsitePublicationCertificateStage stage;
        await using (var scope = provider.CreateAsyncScope())
            stage = await scope.ServiceProvider.GetRequiredService<IWebsitePublicationCertificateSource>().ReadCertificateStageAsync(actor, prepared.Id, lease.Token, policy, Allow, default);
        var revision = Path.Combine(root, WebsiteDraftTls.RevisionDirectory(certificateId, 1, digest)["/runtime/".Length..]);
        Require(File.GetUnixFileMode(revision) == (UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute), "private revision mode0700");
        foreach (var file in new[] { "privkey.pem", "fullchain.pem" })
            Require(File.GetUnixFileMode(Path.Combine(revision, file)) == (UnixFileMode.UserRead | UnixFileMode.UserWrite), "private certificate file mode0600");
        Require(File.ReadAllText(Path.Combine(revision, "fullchain.pem")) == chain, "original chain reached the actual runtime cache");
        var keyBefore = SHA256.HashData(File.ReadAllBytes(Path.Combine(revision, "privkey.pem")));
        var refusals = await rpc.CheckCertificateGuardsAsync(stage); Require(refusals == 8, "eight actual private transport refusals");
        Require(keyBefore.AsSpan().SequenceEqual(SHA256.HashData(File.ReadAllBytes(Path.Combine(revision, "privkey.pem")))), "rejected transport did not overwrite the key");
        var syntax = Path.Combine(root, "certificate-stage-syntax.conf");
        await File.WriteAllTextAsync(syntax, "worker_processes 1; pid /tmp/tls-stage.pid; error_log /dev/stderr crit; events { worker_connections 128; } http { client_body_temp_path /tmp/client; proxy_temp_path /tmp/proxy; fastcgi_temp_path /tmp/fastcgi; uwsgi_temp_path /tmp/uwsgi; scgi_temp_path /tmp/scgi;\n" + stage.Dispatch.Plan.Include + "\n}\n");
        File.SetUnixFileMode(syntax, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        await new BoundedProcessRunner().RunAsync("/usr/bin/docker", ["exec", policy.Runtime.InstanceId, "/usr/sbin/nginx", "-t", "-c", "/runtime/certificate-stage-syntax.conf"],
            null, TimeSpan.FromSeconds(15), "SYNTHETIC_TLS_SYNTAX_FAILED", default);
        File.Delete(syntax);
        try { WebsitePublicationDispatch.Create(actor, lease, new(policy.Runtime, policy.ProtectedListeners)); throw new InvalidOperationException("Legacy TLS execution must remain guarded."); }
        catch (InvalidOperationException error) when (error.Message == "WEBSITE_HTTPS_PUBLICATION_UNAVAILABLE") { }
        Require(before == PublicFiles(root), "certificate stage never changed generation configuration dispatch or receipt files");
        await using (var scope = provider.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PlatformDbContext>();
            var expired = new WebsitePublicationRepository(db, new At(lease.Intent.LeaseExpiresAtUtc!.Value));
            await Denied(() => expired.ReadCertificateStageAsync(actor, prepared.Id, lease.Token, policy, Allow, default));
            byte[] replacement;
            var bytes = material.ExportPkcs8PrivateKey();
            try { replacement = protector.Protect(new(actor.Subject, certificateId, 2, digest), bytes); }
            finally { CryptographicOperations.ZeroMemory(bytes); }
            await new WebsiteCertificateRepository(db, protector, TimeProvider.System).WriteAsync(new(actor.Subject, actor.LoginBinding!, actor.TraceId,
                Guid.NewGuid(), certificateId, 1, "Save", new('d', 64), "已替换测试证书", "SelfSigned", chain, information, digest, replacement), Allow, default);
        }
        await Denied(Stage);
        Require(before == PublicFiles(root), "certificate replacement refusal did not publish");
        File.WriteAllText(Path.Combine(lab, "certificate-stage-scenarios.json"), JsonSerializer.Serialize(new
        {
            passed = true, actualEncryptedSqlWorkerUdsAgentCache = true, originalPayloadAndDeadlineKept = true,
            currentAuthorityAndLeaseAndCertificateRefusals = true, actualNginxSyntaxWithStagedKey = true, transportRefusals = refusals,
            privateDirectory0700AndFiles0600 = true, legacyTlsExecutionRefused = true,
            registeredTlsLifecycleWasControlledFixture = true, actualTlsPublicationOrAuthentikLoginAccepted = false,
            preexistingApplyCalls = applies, actualStageReceipt = stored.State, sourceAuthorizationCalls = authorization
        }));
    }

    private static async Task Denied(Func<Task> action)
    {
        try { await action(); }
        catch (Exception error) when (error is UnauthorizedAccessException or InvalidOperationException or ArgumentException or KeyNotFoundException) { return; }
        throw new InvalidOperationException("Expected certificate authority or state refusal.");
    }
    private static string PublicFiles(string root) => string.Join('|', Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
        .Where(path => !Path.GetRelativePath(root, path).StartsWith("tls/", StringComparison.Ordinal)).Order(StringComparer.Ordinal)
        .Select(path => Path.GetRelativePath(root, path) + ":" + Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path)))));
    private static string AllFiles(string root) => string.Join('|', Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal)
        .Select(path => Path.GetRelativePath(root, path) + ":" + Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path)))));
    private static DateTimeOffset Now() { var ticks = DateTimeOffset.UtcNow.UtcTicks; return new(ticks - ticks % 10, TimeSpan.Zero); }
    private sealed class At(DateTimeOffset now) : TimeProvider { public override DateTimeOffset GetUtcNow() => now; }
    private static void Require(bool valid, string detail) { if (!valid) throw new InvalidOperationException("Certificate stage native proof failed: " + detail); }
}
