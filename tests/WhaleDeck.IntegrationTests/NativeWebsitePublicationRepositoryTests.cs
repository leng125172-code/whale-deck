using System.Text.RegularExpressions;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using WhaleDeck.Application.Abstractions;
using WhaleDeck.Application.Models;
using WhaleDeck.Application.Services;
using WhaleDeck.Application.Sites;
using WhaleDeck.Domain.Entities;
using WhaleDeck.Infrastructure.Identity;
using WhaleDeck.Infrastructure.Persistence;

namespace WhaleDeck.IntegrationTests;

public sealed class WebsitePublicationPostgresFactAttribute : FactAttribute
{
    public WebsitePublicationPostgresFactAttribute()
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WHALEDECK_NATIVE_SITE_PUBLICATION_CONNECTION")))
            Skip = "Requires a dedicated owner-role PostgreSQL database for publication metadata; receipts are explicit fixtures, not Agent acceptance.";
    }
}

public sealed class NativeWebsitePublicationRepositoryTests
{
    [WebsitePublicationPostgresFact]
    public async Task PublicationMetadataSeparatesFrozenDraftsAndRequiresExactReceiptsUnderHostFence()
    {
        var connection = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("WHALEDECK_NATIVE_SITE_PUBLICATION_CONNECTION"));
        if (connection.Database is null || !Regex.IsMatch(connection.Database, "^wdv_sites_[a-f0-9]{16}$") || connection.Username == "postgres")
            throw new InvalidOperationException("Publication metadata requires its dedicated non-superuser database.");
        var options = new DbContextOptionsBuilder<PlatformDbContext>().UseNpgsql(connection.ConnectionString).Options;
        await using (var native = new NpgsqlConnection(connection.ConnectionString))
        {
            await native.OpenAsync();
            await using var query = new NpgsqlCommand("""
                SELECT NOT (r.rolsuper OR r.rolcreatedb OR r.rolcreaterole OR r.rolreplication) AND pg_get_userbyid(d.datdba)=current_user
                FROM pg_roles r CROSS JOIN pg_database d WHERE r.rolname=current_user AND d.datname=current_database()
                """, native);
            Assert.True((bool)(await query.ExecuteScalarAsync())!);
        }
        await using (var db = new PlatformDbContext(options))
        {
            await db.Database.MigrateAsync(); Assert.False(db.Database.HasPendingModelChanges());
            Assert.Empty(await db.WebsitePublicationIntents.ToArrayAsync()); Assert.Equal(0, (await db.WebsitePublicationHosts.SingleAsync()).PublishedVersion);
        }
        var sessions = new MemoryBffSessionStorage(TimeProvider.System); var directory = new Identity();
        var authorization = new WebsiteAuthorization(directory, sessions, TimeProvider.System);
        var owner = Actor("owner", 'a'); var peer = Actor("peer", 'b');
        await Login(owner); await Login(peer);
        var allocation = StaticSiteRuntimePlan.Create(StaticSiteConfiguration.Create([new(Guid.NewGuid(), [new("0.0.0.0", 18080)], ["allocation.example"])], []));
        var runtime = WebsiteRuntimeBinding.Create("whaledeck.sites", "whaledeck.files.sites", new('f', 64), allocation.TopologySha256,
            allocation.Bindings.Select(row => row.Host).ToArray());
        var site = Guid.NewGuid(); var first = await Draft(owner, site, "Create", 0, "old.example");
        var command = Command(owner, site, 1, 0, 0);
        var queued = await Enqueue(command, owner); Assert.Equal("Queued", queued.State);
        Assert.Equal(queued.Id, (await Enqueue(command, owner)).Id);
        var second = await Draft(owner, site, "Replace", 1, "new.example");
        await Assert.ThrowsAsync<ArgumentException>(() => Draft(peer, Guid.NewGuid(), "Create", 0, "old.example"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Draft(owner, site, "DeleteDraft", 2, "new.example"));
        await using (var db = new PlatformDbContext(options))
            await Assert.ThrowsAsync<InvalidOperationException>(() => new WebsitePublicationRepository(db, TimeProvider.System)
                .StartConfirmedAsync(owner, queued.Id, queued.Version, token => Authorize(owner, token), default));
        var lease = await Start(owner, queued);
        Assert.Equal(first.RevisionId, lease.Intent.DraftRevisionId);
        Assert.Equal(1, Assert.Single(WebsitePublicationData.Read(lease.Intent.TargetJson, lease.Intent.TargetSha256)).Draft.Version);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Start(owner, queued));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Cancel(owner, queued.Id, lease.Intent.Version));
        // These are explicit receipt fixtures. No actual root/HTTP/Agent evidence is claimed by this database test.
        var applied = Receipt(lease, "Applied");
        await Assert.ThrowsAsync<ArgumentException>(() => Finish(owner, lease, applied with { RuntimeInstanceId = new('e', 64) }));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Finish(owner, lease with { Token = Guid.NewGuid() }, applied));
        var checks = 0;
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Finish(owner, lease, applied, async token =>
        {
            if (++checks == 2) directory.Administrator = false;
            await authorization.RequireAdministratorAsync(owner, token);
        }));
        directory.Administrator = true; Assert.Equal(2, checks);
        await AssertState(0, queued.Id, "Executing", 0);
        var uncertain = await Finish(owner, lease, Receipt(lease, "Unknown")); Assert.Equal("Unknown", uncertain.State);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Enqueue(Command(owner, site, 2, 0, 0), owner));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Cancel(owner, queued.Id, uncertain.Version));
        var completed = await Finish(owner, lease, applied); Assert.Equal("Applied", completed.State);
        Assert.True((await Finish(owner, lease, applied)).Replayed);
        await AssertState(1, null, "Applied", 1);
        await using (var db = new PlatformDbContext(options))
        {
            Assert.Equal(first.RevisionId, (await db.WebsitePublishedSites.SingleAsync()).DraftRevisionId);
            Assert.Equal(2, (await db.WebsiteDrafts.SingleAsync(row => row.Id == site)).Version);
            Assert.Equal(4, await db.WebsitePublicationEvents.CountAsync(row => row.IntentId == queued.Id));
        }
        await Assert.ThrowsAsync<ArgumentException>(() => Draft(peer, Guid.NewGuid(), "Create", 0, "old.example"));
        var retried = await Enqueue(Command(owner, site, 2, 1, 1), owner); var retryLease = await Start(owner, retried);
        Assert.Equal("Restored", (await Finish(owner, retryLease, Receipt(retryLease, "Restored"))).State);
        await AssertState(1, null, "Restored", 1, retried.Id);
        var next = await Enqueue(Command(owner, site, 2, 1, 1), owner); var nextLease = await Start(owner, next);
        Assert.Equal("Applied", (await Finish(owner, nextLease, Receipt(nextLease, "Applied"))).State);
        await AssertState(2, null, "Applied", 2, next.Id);
        await using (var db = new PlatformDbContext(options))
            Assert.Equal(second.RevisionId, (await db.WebsitePublishedSites.SingleAsync()).DraftRevisionId);
        var peerSite = Guid.NewGuid(); await Draft(peer, peerSite, "Create", 0, "old.example");
        var raceA = Command(owner, site, 2, 2, 2); var raceB = Command(peer, peerSite, 1, 0, 2);
        var raced = await Task.WhenAll(Attempt(raceA, owner), Attempt(raceB, peer));
        var winner = Assert.Single(raced, value => value is not null)!;
        var winnerActor = winner.Id == raceA.Id ? owner : peer;
        Assert.Equal("Cancelled", (await Cancel(winnerActor, winner.Id, 0)).State);
        await using (var db = new PlatformDbContext(options)) Assert.Equal(2, (await db.WebsitePublicationHosts.SingleAsync()).PublishedVersion);
        var stopped = await Enqueue(Command(owner, site, 2, 2, 2, "Unpublish"), owner);
        var stopLease = await Start(owner, stopped);
        Assert.Empty(WebsitePublicationData.Read(stopLease.Intent.TargetJson, stopLease.Intent.TargetSha256));
        Assert.Equal("Applied", (await Finish(owner, stopLease, Receipt(stopLease, "Applied"))).State);
        await using (var db = new PlatformDbContext(options))
        {
            Assert.False((await db.WebsitePublishedSites.SingleAsync(row => row.SiteId == site)).IsActive);
            Assert.Equal(3, (await db.WebsitePublicationHosts.SingleAsync()).PublishedVersion);
            Assert.Equal(2, (await db.WebsiteDrafts.SingleAsync(row => row.Id == site)).Version);
        }
        var resumed = await Enqueue(Command(owner, site, 2, 3, 3), owner);
        var resumeLease = await Start(owner, resumed);
        Assert.Equal("Applied", (await Finish(owner, resumeLease, Receipt(resumeLease, "Applied"))).State);
        await AssertState(4, null, "Applied", 4, resumed.Id);
        // Fail the event insert, after intent/job/outbox/host writes have been staged, and verify full rollback.
        await using (var db = new PlatformDbContext(options)) await db.Database.ExecuteSqlRawAsync("""
            CREATE FUNCTION wdv_pub_fail() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN
                IF EXISTS(SELECT 1 FROM website_publication_intents WHERE id=NEW.intent_id AND trace_id='native-atomic-pub') THEN
                    RAISE EXCEPTION 'expected_publication_atomic_failure' USING ERRCODE='23514'; END IF; RETURN NEW; END $$;
            CREATE TRIGGER wdv_pub_fail BEFORE INSERT ON website_publication_events FOR EACH ROW EXECUTE FUNCTION wdv_pub_fail();
            """);
        long intentsBefore; long jobsBefore; long eventsBefore;
        await using (var db = new PlatformDbContext(options))
        { intentsBefore = await db.WebsitePublicationIntents.LongCountAsync(); jobsBefore = await db.OperationJobs.LongCountAsync(); eventsBefore = await db.WebsitePublicationEvents.LongCountAsync(); }
        var failed = Command(owner with { TraceId = "native-atomic-pub" }, site, 2, 4, 4);
        await Assert.ThrowsAsync<DbUpdateException>(() => Enqueue(failed, owner));
        await using (var db = new PlatformDbContext(options))
        {
            Assert.Equal(intentsBefore, await db.WebsitePublicationIntents.LongCountAsync()); Assert.Equal(jobsBefore, await db.OperationJobs.LongCountAsync());
            Assert.Equal(eventsBefore, await db.WebsitePublicationEvents.LongCountAsync()); Assert.Null((await db.WebsitePublicationHosts.SingleAsync()).ActiveIntentId);
            var payloads = await db.OutboxMessages.Where(row => row.MessageType == "WebsitePublicationRequested").Select(row => row.PayloadJson).ToArrayAsync();
            Assert.DoesNotContain(payloads, payload => JsonDocument.Parse(payload).RootElement.GetProperty("jobId").GetGuid() == failed.Id);
            await db.Database.ExecuteSqlRawAsync("DROP TRIGGER wdv_pub_fail ON website_publication_events; DROP FUNCTION wdv_pub_fail();");
            Assert.Null(await new WebsitePublicationRepository(db, TimeProvider.System).FindOwnedAsync(peer, queued.Id, default));
        }
        // Same owner with a new real BFF login cannot replay the old session's operation.
        var otherLogin = Actor("owner", 'c'); await Login(otherLogin);
        var sameKeyOtherLogin = WebsitePublicationCommand.Create(otherLogin, command.IdempotencyKey, site, 1, 0, 0, "Publish", runtime);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Enqueue(sameKeyOtherLogin, otherLogin));
        checks = 0;
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Enqueue(Command(owner, site, 2, 4, 4), owner, async token =>
        {
            if (++checks == 2) await sessions.RemoveAsync(owner.LoginBinding, null, token);
            await authorization.RequireAdministratorAsync(owner, token);
        }));
        Assert.Equal(2, checks);
        await using (var db = new PlatformDbContext(options))
        {
            Assert.Null((await db.WebsitePublicationHosts.SingleAsync()).ActiveIntentId);
            Assert.Equal(intentsBefore, await db.WebsitePublicationIntents.LongCountAsync());
            Assert.Equal(jobsBefore, await db.OperationJobs.LongCountAsync());
            var immutable = await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE website_publication_intents SET actor_subject='peer', version=version+1 WHERE id={queued.Id}"));
            Assert.Equal(PostgresErrorCodes.CheckViolation, immutable.SqlState);
            immutable = await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE website_publication_events SET message_code='changed' WHERE intent_id={queued.Id}"));
            Assert.Equal(PostgresErrorCodes.CheckViolation, immutable.SqlState);
            immutable = await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM website_published_sites WHERE site_id={site}"));
            Assert.Equal(PostgresErrorCodes.CheckViolation, immutable.SqlState);
            immutable = await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlRawAsync(
                "UPDATE website_publication_host SET version=version+1,published_version=published_version+1,generation=repeat('b',64) WHERE id=1"));
            Assert.Equal(PostgresErrorCodes.CheckViolation, immutable.SqlState);
            var migrations = db.Database.GetMigrations().ToArray();
            var publicationIndex = Array.FindIndex(migrations, value => value.EndsWith("_WebsitePublicationIntents", StringComparison.Ordinal));
            Assert.True(publicationIndex > 0);
            var down = await Assert.ThrowsAsync<PostgresException>(() => db.GetService<IMigrator>().MigrateAsync(migrations[publicationIndex - 1]));
            Assert.Contains("website_publication_downgrade_requires_empty_history", down.MessageText);
            Assert.Contains(migrations[publicationIndex], await db.Database.GetAppliedMigrationsAsync());
            Assert.Equal(4, (await db.WebsitePublicationHosts.SingleAsync()).PublishedVersion);
        }

        async Task Login(TerminalActor actor) => Assert.True(await sessions.CreateAsync(actor.LoginBinding, actor.Subject, new byte[] { 1 }, DateTimeOffset.UtcNow.AddHours(1), default));
        Task Authorize(TerminalActor actor, CancellationToken token) => authorization.RequireAdministratorAsync(actor, token);
        WebsitePublicationCommand Command(TerminalActor actor, Guid id, long draft, long published, long host, string action = "Publish") =>
            WebsitePublicationCommand.Create(actor, Guid.NewGuid(), id, draft, published, host, action, runtime);
        async Task<WebsiteDraftWriteResult> Draft(TerminalActor actor, Guid id, string action, long version, string name)
        {
            await using var db = new PlatformDbContext(options);
            return await new WebsiteDraftRepository(db, TimeProvider.System).WriteAsync(WebsiteDraftWrite.Create(actor, Guid.NewGuid(), action, version,
                "说明站点", runtime.ContentRootId, new(id, [new("0.0.0.0", 18080)], [name])), [], token => Authorize(actor, token), default);
        }
        async Task<WebsitePublicationView> Enqueue(WebsitePublicationCommand cmd, TerminalActor actor, Func<CancellationToken, Task>? auth = null)
        {
            await using var db = new PlatformDbContext(options);
            return await new WebsitePublicationRepository(db, TimeProvider.System).EnqueueAsync(cmd, [], auth ?? (token => Authorize(actor, token)), default);
        }
        async Task<WebsitePublicationLease> Start(TerminalActor actor, WebsitePublicationView view)
        {
            await using var db = new PlatformDbContext(options);
            return await new WebsitePublicationRepository(db, TimeProvider.System).StartAsync(actor, view.Id, view.Version, token => Authorize(actor, token), default);
        }
        async Task<WebsitePublicationView> Finish(TerminalActor actor, WebsitePublicationLease lease, WebsitePublicationReceipt evidence, Func<CancellationToken, Task>? auth = null)
        {
            await using var db = new PlatformDbContext(options);
            return await new WebsitePublicationRepository(db, TimeProvider.System).FinishAsync(actor, lease.Intent.Id, lease.Token, evidence, auth ?? (token => Authorize(actor, token)), default);
        }
        async Task<WebsitePublicationView> Cancel(TerminalActor actor, Guid id, long version)
        {
            await using var db = new PlatformDbContext(options);
            return await new WebsitePublicationRepository(db, TimeProvider.System).CancelQueuedAsync(actor, id, version, token => Authorize(actor, token), default);
        }
        async Task<WebsitePublicationView?> Attempt(WebsitePublicationCommand cmd, TerminalActor actor)
        {
            try { return await Enqueue(cmd, actor); }
            catch (InvalidOperationException error) when (error.Message == "WEBSITE_PUBLICATION_HOST_BUSY") { return null; }
        }
        async Task AssertState(long hostVersion, Guid? active, string state, int publishedVersion, Guid? operation = null)
        {
            await using var db = new PlatformDbContext(options); var host = await db.WebsitePublicationHosts.SingleAsync();
            Assert.Equal(hostVersion, host.PublishedVersion); Assert.Equal(active, host.ActiveIntentId);
            var id = operation ?? queued.Id;
            Assert.Equal(state, (await db.WebsitePublicationIntents.SingleAsync(row => row.Id == id)).State);
            Assert.Equal(publishedVersion, (await db.WebsitePublishedSites.SingleOrDefaultAsync(row => row.SiteId == site))?.Version ?? 0);
        }
    }
    private static WebsitePublicationReceipt Receipt(WebsitePublicationLease lease, string outcome) => new(lease.Intent.Id, lease.Intent.RuntimeInstanceId,
        lease.Intent.PreviousGeneration, lease.Intent.TargetGeneration, lease.Intent.TopologySha256, outcome);
    private static TerminalActor Actor(string subject, char reference) => new(subject, null, [], BffSessionValidation.Binding(new string(reference, 64)), "native-publication-metadata", null);
    private sealed class Identity : IPrivilegedIdentityDirectory
    {
        internal bool Administrator { get; set; } = true;
        public Task<CurrentUserDto> ResolveForPrivilegedActionAsync(string subject, string? name, CancellationToken token)
        { token.ThrowIfCancellationRequested(); return Task.FromResult(new CurrentUserDto(subject, name, [], Administrator, DateTimeOffset.UtcNow.AddHours(1))); }
    }
}
