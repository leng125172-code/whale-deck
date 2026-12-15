using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;
using Npgsql;
using WhaleDeck.Application.Models;
using WhaleDeck.Application.Services;
using WhaleDeck.Application.Sites;
using WhaleDeck.Domain.Entities;
using WhaleDeck.Infrastructure.Agent;
using WhaleDeck.Infrastructure.Persistence;

namespace WhaleDeck.IntegrationTests;

public sealed class WebsiteDeliveryRetentionPostgresFactAttribute : FactAttribute
{
    public WebsiteDeliveryRetentionPostgresFactAttribute()
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WHALEDECK_NATIVE_DELIVERY_RETENTION_CONNECTION")))
            Skip = "Requires a dedicated non-superuser PostgreSQL database for encrypted delivery retention and capacity.";
    }
}

public sealed class NativeWebsiteDeliveryRetentionTests
{
    private static readonly SiteListener[] Allocation = [new("127.0.0.1", 18443)];

    [WebsiteDeliveryRetentionPostgresFact]
    public async Task ExpiredPacketsRetainAuditAndActiveWorkWhileFullCapacityRejectsAndRecovers()
    {
        var connection = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("WHALEDECK_NATIVE_DELIVERY_RETENTION_CONNECTION"));
        if (connection.Database is null || !Regex.IsMatch(connection.Database, "^wdv_delivery_[a-f0-9]{16}$") || connection.Username == "postgres")
            throw new InvalidOperationException("Delivery retention needs its dedicated owned database.");
        var options = new DbContextOptionsBuilder<PlatformDbContext>().UseNpgsql(connection.ConnectionString).Options;
        await using (var check = new NpgsqlConnection(connection.ConnectionString))
        {
            await check.OpenAsync();
            await using var query = new NpgsqlCommand("SELECT NOT (rolsuper OR rolcreatedb OR rolcreaterole OR rolreplication) FROM pg_roles WHERE rolname=current_user", check);
            Assert.True((bool)(await query.ExecuteScalarAsync())!);
        }
        var directory = Directory.CreateTempSubdirectory("wd-delivery-retention-");
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(directory.FullName, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var started = DateTimeOffset.UtcNow;
        var expiredClock = new At(started.AddMinutes(-10)); var futureClock = new At(started.AddHours(1));
        using var material = WebsiteCertificateMaterial.CreateSelfSigned(["*.retention.test"], WebsiteCertificateKeyAlgorithm.EcdsaP256, 7, new At(started.AddHours(-1)));
        var protector = new WebsiteCertificateKeyProtector(DataProtectionProvider.Create(directory));
        var secretPath = Path.Combine(directory.FullName, "capability.key"); var secret = RandomNumberGenerator.GetBytes(32);
        await File.WriteAllBytesAsync(secretPath, secret); CryptographicOperations.ZeroMemory(secret);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(secretPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        var sealer = new WebsiteCertificateRuntimeSealer(protector, new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Agent:CapabilityKeyFile"] = secretPath }).Build());
        var empty = StaticSiteRuntimePlan.CreateAllocated(StaticSiteConfiguration.Create([], []), Allocation);
        var runtime = WebsiteRuntimeBinding.Create("site-runtime", "sites", new('a', 64), empty.TopologySha256, Allocation);
        var evidence = new Dictionary<string, object>();
        try
        {
            // Create the draft with the current repository, then seed the delivery on the original schema.
            await using (var db = new PlatformDbContext(options))
                await db.Database.MigrateAsync();
            var owner = await CreateOwner(0);
            await using (var db = new PlatformDbContext(options))
            {
                await db.GetService<IMigrator>().MigrateAsync("20261214145425_WebsitePublicationDeliveries");
                Assert.Equal("20261214145425_WebsitePublicationDeliveries", (await db.Database.GetAppliedMigrationsAsync()).Last());
            }
            var legacy = await SeedPreviousVersion(owner, futureClock);
            var originalPayload = legacy.Delivery.EnvelopeJson;
            await using (var db = new PlatformDbContext(options))
            {
                await db.Database.MigrateAsync(); Assert.Empty(await db.Database.GetPendingMigrationsAsync());
                Assert.False(db.Database.HasPendingModelChanges());
                Assert.Equal(originalPayload, (await db.WebsitePublicationDeliveries.AsNoTracking().SingleAsync()).EnvelopeJson);
            }
            Assert.Equal(0, await Retire());
            var expired = await Prepare(owner, expiredClock);
            WebsitePublicationDelivery expiredPacket;
            await using (var db = new PlatformDbContext(options))
                expiredPacket = await db.WebsitePublicationDeliveries.AsNoTracking().SingleAsync(row => row.PlanId == expired.Id);
            await using (var db = new PlatformDbContext(options))
            await using (var transaction = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead))
            {
                var error = await Assert.ThrowsAsync<PostgresException>(() => new WebsitePublicationDeliveryRetentionRepository(db).RetireAsync(256, default));
                Assert.Equal("25000", error.SqlState);
                Assert.Contains("website_delivery_retention_requires_read_committed", error.MessageText, StringComparison.Ordinal);
                await transaction.RollbackAsync();
            }
            evidence["repeatableReadRefusedBeforeCleanup"] = true;
            await using (var db = new PlatformDbContext(options))
            await using (var transaction = await db.Database.BeginTransactionAsync())
            {
                Assert.Equal(1, await new WebsitePublicationDeliveryRetentionRepository(db).RetireAsync(256, default));
                Assert.False(await db.WebsitePublicationDeliveries.AnyAsync(row => row.PlanId == expired.Id));
                Assert.True(await db.WebsitePublicationDeliveryRetirements.AnyAsync(row => row.PlanId == expired.Id));
                await transaction.RollbackAsync();
            }
            await using (var db = new PlatformDbContext(options))
            {
                Assert.True(await db.WebsitePublicationDeliveries.AnyAsync(row => row.PlanId == expired.Id));
                Assert.False(await db.WebsitePublicationDeliveryRetirements.AnyAsync(row => row.PlanId == expired.Id));
                Assert.False(await db.AuditEvents.AnyAsync(row => row.Action == "websites.publication.delivery.retire"));
            }
            var competing = await Task.WhenAll(Retire(), Retire()); Assert.Equal(1, competing.Sum());
            Assert.Equal(0, await Retire());
            await CheckRetired(expired, expiredPacket);
            await using (var db = new PlatformDbContext(options))
            {
                db.WebsitePublicationDeliveries.Add(expiredPacket);
                var error = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
                Assert.Contains("website_publication_delivery_already_retired", error.InnerException!.Message, StringComparison.Ordinal);
            }
            var replay = await Prepare(owner, TimeProvider.System, expired.IdempotencyKey);
            Assert.Equal(expired.PlanJson, replay.PlanJson); Assert.Equal(expired.ExpiresAtUtc, replay.ExpiresAtUtc);
            evidence["rollbackAndConcurrentSingleRetirement"] = true;
            evidence["oldPublicPlanAndExpiredKeyReplayPreserved"] = true;

            var active = await Prepare(owner, expiredClock);
            await Register(active, owner);
            Assert.Equal(0, await Retire());
            await Advance(active, "Executing"); Assert.Equal(0, await Retire());
            await Advance(active, "Unknown"); Assert.Equal(0, await Retire());
            await Advance(active, "Restored"); Assert.Equal(1, await Retire());
            evidence["queuedExecutingUnknownProtectedAndSettledRetired"] = true;

            var pressure = await Prepare(owner, expiredClock);
            await using (var db = new PlatformDbContext(options))
            {
                db.OperationJobs.Add(Job(pressure, owner)); await db.SaveChangesAsync();
            }
            Assert.Equal(0, await Retire());
            var count = 2;
            for (var actorIndex = 1; count < 4096; actorIndex++)
            {
                var nextOwner = await CreateOwner(actorIndex);
                await using var db = new PlatformDbContext(options);
                var publisher = new WebsitePublicationRepository(db, futureClock, protector, sealer);
                for (var index = 0; index < 128 && count < 4096; index++)
                {
                    var command = Command(nextOwner, Guid.NewGuid());
                    _ = await publisher.PrepareAsync(command, [], Allow, default); count++;
                }
                evidence["preparedPacketCount"] = count; WriteEvidence();
            }
            var fresh = await CreateOwner(100);
            var rejected = Command(fresh, Guid.NewGuid());
            await using (var db = new PlatformDbContext(options))
            {
                Assert.Equal(4096, await db.WebsitePublicationDeliveries.CountAsync());
                var error = await Assert.ThrowsAsync<InvalidOperationException>(() => new WebsitePublicationRepository(db, futureClock, protector, sealer)
                    .PrepareAsync(rejected, [], Allow, default));
                Assert.Equal("WEBSITE_PUBLICATION_DELIVERY_RETENTION_REQUIRED", error.Message);
                Assert.False(await db.WebsitePublicationPlans.AnyAsync(row => row.Id == rejected.Id));
                Assert.False(await db.AuditEvents.AnyAsync(row => row.Action == "websites.publication.plan" && row.TargetId == fresh.Draft.Draft.SiteId.ToString("D")));
            }
            evidence["actual4096CapacityAndRejected4097"] = true; WriteEvidence();
            // A pending job without an intent is conservatively protected. Complete its registered lifecycle before freeing its slot.
            await Register(pressure, owner, existingJob: true);
            await Advance(pressure, "Executing"); await Advance(pressure, "Unknown");
            Assert.Equal(0, await Retire());
            await Advance(pressure, "Restored");
            var recovered = await Prepare(fresh, futureClock, rejected.IdempotencyKey);
            Assert.Equal(rejected.Id, recovered.Id);
            await using (var db = new PlatformDbContext(options))
            {
                Assert.Equal(4096, await db.WebsitePublicationDeliveries.CountAsync());
                Assert.False(await db.WebsitePublicationDeliveries.AnyAsync(row => row.PlanId == pressure.Id));
                Assert.True(await db.WebsitePublicationDeliveryRetirements.AnyAsync(row => row.PlanId == pressure.Id));
                Assert.Equal(originalPayload, (await db.WebsitePublicationDeliveries.AsNoTracking().SingleAsync(row => row.PlanId == legacy.Plan.Id)).EnvelopeJson);
                Assert.Equal(3, await db.WebsitePublicationDeliveryRetirements.CountAsync());
                var error = await Assert.ThrowsAsync<PostgresException>(() => db.GetService<IMigrator>().MigrateAsync("20261214145425_WebsitePublicationDeliveries"));
                Assert.Contains("website_delivery_retirement_downgrade_requires_empty_history", error.MessageText, StringComparison.Ordinal);
            }
            Assert.Equal(0, await Retire());
            evidence["automaticRetirementRestoredCapacity"] = true; evidence["passed"] = true; WriteEvidence();
        }
        finally { directory.Delete(recursive: true); }

        async Task<Owner> CreateOwner(int index)
        {
            var actor = new TerminalActor("retention" + index, null, [], BffSessionValidation.Binding(new('a', 64)), "delivery-retention-native", null);
            var certificateId = Guid.NewGuid(); var pem = material.ExportCertificateChainPem(); var info = JsonSerializer.Serialize(material.Information);
            var digest = WebsiteDraftWrite.Hash(pem + "\n" + info); var key = material.ExportPkcs8PrivateKey(); byte[] encrypted;
            try { encrypted = protector.Protect(new(actor.Subject, certificateId, 1, digest), key); }
            finally { CryptographicOperations.ZeroMemory(key); }
            await using (var db = new PlatformDbContext(options))
                await new WebsiteCertificateRepository(db, protector, TimeProvider.System).WriteAsync(new(actor.Subject, actor.LoginBinding!, actor.TraceId,
                    Guid.NewGuid(), certificateId, 0, "Save", new('c', 64), "保留测试", "SelfSigned", pem, info, digest, encrypted), Allow, default);
            var site = Guid.NewGuid(); var write = WebsiteDraftWrite.Create(actor, Guid.NewGuid(), "Create", 0, "保留测试" + index, "sites",
                new(site, Allocation, [actor.Subject + ".retention.test"]), new(certificateId, 1, Allocation));
            await using var draftDb = new PlatformDbContext(options);
            var draft = await new WebsiteDraftRepository(draftDb, TimeProvider.System, protector).WriteAsync(write, [], Allow, default);
            return new(actor, draft, certificateId);
        }

        WebsitePublicationCommand Command(Owner owner, Guid key) => WebsitePublicationCommand.Create(owner.Actor, key, owner.Draft.Draft.SiteId, 1, 0, 0, "Publish", runtime);

        async Task<WebsitePublicationPlan> Prepare(Owner owner, TimeProvider clock, Guid? key = null)
        {
            await using var db = new PlatformDbContext(options);
            return await new WebsitePublicationRepository(db, clock, protector, sealer).PrepareAsync(Command(owner, key ?? Guid.NewGuid()), [], Allow, default);
        }

        async Task<(WebsitePublicationPlan Plan, WebsitePublicationDelivery Delivery)> SeedPreviousVersion(Owner owner, TimeProvider clock)
        {
            var command = Command(owner, Guid.NewGuid());
            var target = new[] { new WebsitePublicationSite(owner.Draft.RevisionId, owner.Draft.Draft) };
            var selected = WebsitePublicationData.ApprovalPlan(target, Allocation, []);
            var approval = new WebsitePublicationApproval(command.Id, command.SiteId, command.IdempotencyKey, owner.Actor.Subject, owner.Actor.LoginBinding!,
                1, 0, 0, "Publish", runtime.HostResourceId, "sites", runtime.InstanceId, runtime.TopologySha256, Allocation, owner.Draft.RevisionId,
                WebsitePublicationData.Bootstrap, selected.Generation, WebsiteDraftWrite.Hash("[]"), WebsiteDraftWrite.Hash(WebsitePublicationData.Serialize(target)), owner.Draft.Draft.Tls);
            var json = approval.Serialize(); var instant = clock.GetUtcNow(); instant = new(instant.UtcTicks - instant.UtcTicks % 10, TimeSpan.Zero);
            var plan = new WebsitePublicationPlan { Id = command.Id, SiteId = command.SiteId, IdempotencyKey = command.IdempotencyKey,
                ActorSubject = owner.Actor.Subject, LoginBinding = owner.Actor.LoginBinding!, RequestSha256 = command.RequestSha256,
                PlanJson = json, PlanSha256 = WebsiteDraftWrite.Hash(json), CreatedAtUtc = instant, ExpiresAtUtc = instant.AddMinutes(5) };
            await using var db = new PlatformDbContext(options);
            var cert = await db.WebsiteCertificates.AsNoTracking().SingleAsync(row => row.Id == owner.CertificateId);
            var envelope = sealer.Seal(WebsitePublicationDeliveryData.Binding(plan), cert.CertificateChainPem, cert.ProtectedKey!, clock);
            var delivery = WebsitePublicationDeliveryData.Create(plan, envelope);
            db.WebsitePublicationPlans.Add(plan); db.WebsitePublicationDeliveries.Add(delivery); await db.SaveChangesAsync(); return (plan, delivery);
        }

        async Task<int> Retire()
        { await using var db = new PlatformDbContext(options); return await new WebsitePublicationDeliveryRetentionRepository(db).RetireAsync(256, default); }

        async Task CheckRetired(WebsitePublicationPlan plan, WebsitePublicationDelivery packet)
        {
            await using var db = new PlatformDbContext(options);
            var receipt = await db.WebsitePublicationDeliveryRetirements.AsNoTracking().SingleAsync(row => row.PlanId == plan.Id);
            Assert.Equal(packet.EnvelopeSha256, receipt.EnvelopeSha256); Assert.True(receipt.RetiredAtUtc >= packet.ExpiresAtUtc);
            var audit = await db.AuditEvents.AsNoTracking().SingleAsync(row => row.Id == receipt.AuditEventId);
            Assert.Contains(packet.EnvelopeSha256, audit.DetailJson!, StringComparison.Ordinal); Assert.DoesNotContain("BEGIN", audit.DetailJson!, StringComparison.Ordinal);
            Assert.Equal(plan.PlanJson, (await db.WebsitePublicationPlans.AsNoTracking().SingleAsync(row => row.Id == plan.Id)).PlanJson);
            Assert.False(await db.WebsitePublicationDeliveries.AnyAsync(row => row.PlanId == plan.Id));
            var error = await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlInterpolatedAsync(
                $"DELETE FROM website_publication_delivery_retirements WHERE plan_id={plan.Id}"));
            Assert.Equal(PostgresErrorCodes.CheckViolation, error.SqlState);
            error = await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE audit_events SET result='changed' WHERE id={receipt.AuditEventId}"));
            Assert.Equal(PostgresErrorCodes.CheckViolation, error.SqlState);
        }

        OperationJob Job(WebsitePublicationPlan plan, Owner owner) => new() { Id = plan.Id, JobType = "websites.publish", ActorSubject = owner.Actor.Subject,
            ResourceId = plan.SiteId, IdempotencyKey = plan.IdempotencyKey.ToString("D"), Phase = "AwaitingWebsitePublication", CreatedAtUtc = plan.CreatedAtUtc };

        async Task Register(WebsitePublicationPlan plan, Owner owner, bool existingJob = false)
        {
            var approval = WebsitePublicationApproval.Read(plan); var target = WebsitePublicationData.Serialize([new(owner.Draft.RevisionId, owner.Draft.Draft)]);
            await using var db = new PlatformDbContext(options); await using var transaction = await db.Database.BeginTransactionAsync();
            var job = existingJob ? await db.OperationJobs.SingleAsync(row => row.Id == plan.Id) : Job(plan, owner);
            if (!existingJob) db.OperationJobs.Add(job);
            var intent = new WebsitePublicationIntent { Id = plan.Id, SiteId = plan.SiteId, DraftRevisionId = owner.Draft.RevisionId,
                IdempotencyKey = plan.IdempotencyKey, ActorSubject = plan.ActorSubject, LoginBinding = plan.LoginBinding, TraceId = owner.Actor.TraceId,
                Action = "Publish", RequestSha256 = plan.RequestSha256, HostResourceId = runtime.HostResourceId, ContentRootId = "sites",
                RuntimeInstanceId = runtime.InstanceId, TopologySha256 = runtime.TopologySha256, PreviousGeneration = WebsitePublicationData.Bootstrap,
                TargetGeneration = approval.TargetGeneration, AllocationJson = JsonSerializer.Serialize(Allocation, WebsitePublicationData.Json),
                BeforeJson = "[]", BeforeSha256 = WebsiteDraftWrite.Hash("[]"), TargetJson = target, TargetSha256 = WebsiteDraftWrite.Hash(target),
                CreatedAtUtc = plan.CreatedAtUtc.AddMinutes(1) };
            db.WebsitePublicationIntents.Add(intent);
            var stored = await db.WebsitePublicationPlans.SingleAsync(row => row.Id == plan.Id);
            stored.State = "Registered"; stored.SettledAtUtc = plan.CreatedAtUtc.AddMinutes(1);
            var host = await db.WebsitePublicationHosts.SingleAsync(); host.Version++; host.ActiveIntentId = plan.Id;
            host.HostResourceId = runtime.HostResourceId; host.ContentRootId = "sites"; host.RuntimeInstanceId = runtime.InstanceId; host.TopologySha256 = runtime.TopologySha256;
            History(db, intent, job);
            await db.SaveChangesAsync(); await transaction.CommitAsync();
        }

        async Task Advance(WebsitePublicationPlan plan, string state)
        {
            await using var db = new PlatformDbContext(options); await using var transaction = await db.Database.BeginTransactionAsync();
            var intent = await db.WebsitePublicationIntents.SingleAsync(row => row.Id == plan.Id); var job = await db.OperationJobs.SingleAsync(row => row.Id == plan.Id);
            intent.State = state; intent.Version++; job.Version++;
            if (state == "Executing")
            {
                intent.LeaseToken = Guid.NewGuid(); intent.RootStartedAtUtc = plan.CreatedAtUtc.AddMinutes(2); intent.LeaseExpiresAtUtc = intent.RootStartedAtUtc.Value.AddSeconds(90);
                job.State = "Running"; job.StartedAtUtc = intent.RootStartedAtUtc; job.AgentOperationId = plan.Id; job.Phase = "ApplyingWebsitePublication";
            }
            else
            {
                var receipt = new WebsitePublicationReceipt(plan.Id, runtime.InstanceId, intent.PreviousGeneration, intent.TargetGeneration, runtime.TopologySha256, state);
                intent.EvidenceJson = JsonSerializer.Serialize(receipt, WebsitePublicationData.Json); intent.EvidenceSha256 = WebsiteDraftWrite.Hash(intent.EvidenceJson);
                job.State = state == "Unknown" ? "Unknown" : "Failed";
                job.Phase = state == "Unknown" ? "AwaitingWebsiteReconciliation" : "Completed";
                if (state == "Restored")
                {
                    intent.CompletedAtUtc = intent.RootStartedAtUtc!.Value.AddSeconds(30); job.CompletedAtUtc = intent.CompletedAtUtc;
                    var host = await db.WebsitePublicationHosts.SingleAsync(); host.ActiveIntentId = null; host.Version++;
                }
            }
            History(db, intent, job);
            await db.SaveChangesAsync(); await transaction.CommitAsync();
        }

        static void History(PlatformDbContext db, WebsitePublicationIntent intent, OperationJob job)
        {
            var code = "WEBSITE_PUBLICATION_" + intent.State.ToUpperInvariant();
            db.WebsitePublicationEvents.Add(new() { IntentId = intent.Id, Sequence = intent.Version, State = intent.State,
                MessageCode = code, RequestSha256 = intent.RequestSha256, EvidenceSha256 = intent.EvidenceSha256, CreatedAtUtc = intent.CreatedAtUtc });
            db.OperationJobEvents.Add(new() { JobId = job.Id, Sequence = intent.Version + 1, State = job.State, Phase = job.Phase,
                MessageCode = code, OccurredAtUtc = intent.CreatedAtUtc });
        }

        void WriteEvidence()
        {
            var path = Environment.GetEnvironmentVariable("WHALEDECK_NATIVE_DELIVERY_RETENTION_EVIDENCE");
            if (!string.IsNullOrEmpty(path))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
                File.WriteAllText(path, JsonSerializer.Serialize(evidence));
            }
        }
    }

    private static Task Allow(CancellationToken token) { token.ThrowIfCancellationRequested(); return Task.CompletedTask; }
    private sealed class At(DateTimeOffset now) : TimeProvider { public override DateTimeOffset GetUtcNow() => now; }
    private sealed record Owner(TerminalActor Actor, WebsiteDraftWriteResult Draft, Guid CertificateId);
}
