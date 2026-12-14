using System.Text.RegularExpressions;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using WhaleDeck.Application.Abstractions;
using WhaleDeck.Application.Models;
using WhaleDeck.Application.Services;
using WhaleDeck.Application.Sites;
using WhaleDeck.Infrastructure.Agent;
using WhaleDeck.Infrastructure.Identity;
using WhaleDeck.Infrastructure.Persistence;

namespace WhaleDeck.IntegrationTests;

public sealed class WebsitePublicationPlanningPostgresFactAttribute : FactAttribute
{
    public WebsitePublicationPlanningPostgresFactAttribute()
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WHALEDECK_NATIVE_SITE_PLANNING_CONNECTION")))
            Skip = "Requires a fourth dedicated application-owner PostgreSQL database; confirms metadata, not actual Agent publication.";
    }
}

public sealed class NativeWebsitePublicationPlanningTests
{
    [WebsitePublicationPlanningPostgresFact]
    public async Task SignedConfirmationAndExpiryResolutionSerializeRegistrationWithoutRenewalOrFalseAbsence()
    {
        var connection = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("WHALEDECK_NATIVE_SITE_PLANNING_CONNECTION"));
        if (connection.Database is null || !Regex.IsMatch(connection.Database, "^wdv_sites_[a-f0-9]{16}$") || connection.Username == "postgres")
            throw new InvalidOperationException("Publication planning requires its dedicated non-superuser database.");
        var options = new DbContextOptionsBuilder<PlatformDbContext>().UseNpgsql(connection.ConnectionString,
            npgsql => npgsql.EnableRetryOnFailure(3)).Options;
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
        { await db.Database.MigrateAsync(); Assert.False(db.Database.HasPendingModelChanges()); }
        var clock = new Clock(); var identity = new Directory(clock);
        var sessions = new MemoryBffSessionStorage(clock); var authorization = new WebsiteAuthorization(identity, sessions, clock);
        var actor = new TerminalActor("planner", null, [], BffSessionValidation.Binding(new string('a', 64)), "native-signed-plan", null);
        var otherLogin = actor with { LoginBinding = BffSessionValidation.Binding(new string('b', 64)) };
        await Login(actor); await Login(otherLogin);
        var configuration = StaticSiteConfiguration.Create([new(Guid.NewGuid(), [new("127.0.0.1", 18080)], ["allocation.example"])], []);
        var allocation = StaticSiteRuntimePlan.Create(configuration);
        var runtime = WebsiteRuntimeBinding.Create("whaledeck.sites", "whaledeck.files.sites", new('f', 64), allocation.TopologySha256,
            allocation.Bindings.Select(row => row.Host).ToArray());
        var policy = new WebsitePublicationPolicy(runtime, []);
        var dataProtection = new EphemeralDataProtectionProvider();
        var protector = new WebsitePublicationPlanProtector(dataProtection);
        var site = Guid.NewGuid(); await Draft(site, "Create", 0, "first.example");
        var key = Guid.NewGuid(); var plan = await Prepare(site, 1, key);
        var repeat = await Prepare(site, 1, key);
        Assert.Equal(plan.Id, repeat.Id); Assert.Equal(plan.ExpiresAtUtc, repeat.ExpiresAtUtc);
        Assert.Equal(protector.Verify(plan.Confirmation), new WebsitePublicationPlanProtector(dataProtection).Verify(repeat.Confirmation));
        Assert.Equal("Ready", (await Resolve(plan)).State); await Counts(0, null);
        await Assert.ThrowsAsync<ArgumentException>(() => Confirm(plan, false));
        var corrupt = plan with { Confirmation = "x" + plan.Confirmation[1..] };
        await Assert.ThrowsAsync<ArgumentException>(() => Confirm(corrupt));
        await using (var db = new PlatformDbContext(options))
        {
            var service = Service(db);
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.ConfirmAsync(otherLogin, plan.Confirmation, true, default));
        }
        var applied = await Confirm(plan); Assert.Equal("Queued", applied.State);
        Assert.Equal("Registered", (await Resolve(plan)).State);
        Assert.Equal(plan.Id, (await Resolve(plan)).Publication!.Id);
        clock.Advance(TimeSpan.FromMinutes(6)); // Replay resolves the existing job even after plan expiry.
        Assert.True((await Confirm(plan)).Replayed); await Counts(1, plan.Id);
        await Cancel(applied);

        // A draft edit invalidates the reviewed plan; the old key never renews into a new plan.
        var staleKey = Guid.NewGuid(); var stale = await Prepare(site, 1, staleKey);
        await Draft(site, "Replace", 1, "second.example");
        await Assert.ThrowsAsync<InvalidOperationException>(() => Confirm(stale));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Prepare(site, 2, staleKey));
        var renewed = await Prepare(site, 2, Guid.NewGuid());
        await using (var db = new PlatformDbContext(options))
        {
            var changedRuntime = WebsiteRuntimeBinding.Create(runtime.HostResourceId, runtime.ContentRootId, new('e', 64), runtime.TopologySha256, runtime.Allocation);
            await Assert.ThrowsAsync<InvalidOperationException>(() => Service(db, new(changedRuntime, [])).ConfirmAsync(actor, renewed.Confirmation, true, default));
        }
        await using (var db = new PlatformDbContext(options))
        {
            await Assert.ThrowsAsync<ArgumentException>(() => Service(db, new(runtime, runtime.Allocation)).ConfirmAsync(actor, renewed.Confirmation, true, default));
        }
        await Counts(1, null);

        // Negative resolution waits for the same advisory gate as a delayed registration.
        // The final authorization is deliberately held after SQL SaveChanges.
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var delayed = DelayConfirm();
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(15));
        clock.Advance(TimeSpan.FromMinutes(6));
        var resolver = Resolve(renewed);
        try { await RequireBlockedResolution(); }
        finally { release.TrySetResult(); }
        await Assert.ThrowsAsync<InvalidOperationException>(() => delayed);
        var expired = await resolver; Assert.Equal("Expired", expired.State); Assert.Null(expired.Publication);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Confirm(renewed));
        Assert.Equal(renewed.ExpiresAtUtc, (await Prepare(site, 2, await KeyOf(renewed.Id))).ExpiresAtUtc);
        await Counts(1, null);
        await using (var db = new PlatformDbContext(options))
        {
            var oldCommand = (await db.WebsitePublicationPlans.AsNoTracking().SingleAsync(row => row.Id == renewed.Id));
            var command = WebsitePublicationApproval.Read(oldCommand).Command(actor);
            await Assert.ThrowsAsync<InvalidOperationException>(() => new WebsitePublicationRepository(db, clock).EnqueueAsync(command, [], Auth, default));
        }

        // Late live authority loss rolls back plan transition, job, host fence and outbox together.
        var revoked = await Prepare(site, 2, Guid.NewGuid());
        await using (var db = new PlatformDbContext(options))
        {
            var checks = 0;
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => new WebsitePublicationRepository(db, clock).ConfirmAsync(actor,
                protector.Verify(revoked.Confirmation), runtime, [], async ct =>
                { if (++checks == 2) identity.Administrator = false; await Auth(ct); }, default));
            Assert.Equal(2, checks);
        }
        identity.Administrator = true; await Counts(1, null); Assert.Equal("Ready", (await Resolve(revoked)).State);
        await using (var db = new PlatformDbContext(options))
        {
            var checks = 0;
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => new WebsitePublicationRepository(db, clock).ConfirmAsync(actor,
                protector.Verify(revoked.Confirmation), runtime, [], async ct =>
                { if (++checks == 2) await sessions.RemoveAsync(actor.LoginBinding, null, ct); await Auth(ct); }, default));
        }
        await Login(actor); await Counts(1, null); Assert.Equal("Ready", (await Resolve(revoked)).State);
        var claims = protector.Verify(revoked.Confirmation);
        await using (var db = new PlatformDbContext(options))
            await Assert.ThrowsAsync<ArgumentException>(() => new WebsitePublicationRepository(db, clock).ResolveAsync(actor,
                claims with { PlanSha256 = new('0', 64) }, Auth, default));

        // Two independently scoped confirmations compete for the single host slot; only one queues work.
        var peerSite = Guid.NewGuid(); await Draft(peerSite, "Create", 0, "peer.example");
        var peerPlan = await Prepare(peerSite, 1, Guid.NewGuid());
        var raced = await Task.WhenAll(TryConfirm(revoked), TryConfirm(peerPlan));
        var winner = Assert.Single(raced.OfType<WebsitePublicationView>()); await Counts(2, winner.Id);
        var loser = winner.Id == revoked.Id ? peerPlan : revoked;
        // Gateway responses below are explicit fixtures, never actual Root evidence.
        // The production coordinator and committed PostgreSQL fence are exercised directly.
        var gateway = new LostResponseGateway();
        await using (var db = new PlatformDbContext(options))
        {
            var checks = 0;
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => new WebsitePublicationRepository(db, clock)
                .StartConfirmedAsync(actor, winner.Id, winner.Version, async ct =>
                { if (++checks == 2) identity.Administrator = false; await Auth(ct); }, default));
            Assert.Equal(2, checks);
        }
        identity.Administrator = true;
        using (var cancelled = new CancellationTokenSource())
        await using (var db = new PlatformDbContext(options))
        {
            var checks = 0;
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new WebsitePublicationRepository(db, clock)
                .StartConfirmedAsync(actor, winner.Id, winner.Version, async ct =>
                { await Auth(ct); if (++checks == 2) cancelled.Cancel(); }, cancelled.Token));
            Assert.Equal(2, checks);
        }
        await using (var db = new PlatformDbContext(options))
        {
            var stillQueued = await db.WebsitePublicationIntents.AsNoTracking().SingleAsync(row => row.Id == winner.Id);
            Assert.Equal("Queued", stillQueued.State); Assert.Null(stillQueued.LeaseToken); Assert.Null(stillQueued.RootStartedAtUtc);
            Assert.Equal("Queued", (await db.OperationJobs.AsNoTracking().SingleAsync(row => row.Id == winner.Id)).State);
            Assert.Single(await db.WebsitePublicationEvents.AsNoTracking().Where(row => row.IntentId == winner.Id).ToArrayAsync());
        }
        Assert.Equal(0, gateway.Applies);
        gateway.BeforeApply = async dispatch =>
        {
            await using var db = new PlatformDbContext(options);
            var committed = await db.WebsitePublicationIntents.AsNoTracking().SingleAsync(row => row.Id == winner.Id);
            Assert.Equal("Executing", committed.State); Assert.NotNull(committed.RootStartedAtUtc);
            Assert.Equal(dispatch.LeaseToken, committed.LeaseToken);
            Assert.Equal(winner.Id, (await db.WebsitePublicationHosts.AsNoTracking().SingleAsync()).ActiveIntentId);
        };
        await Assert.ThrowsAsync<IOException>(() => Execute());
        Assert.Equal(1, gateway.Applies); await Counts(2, winner.Id);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Execute());
        clock.Advance(TimeSpan.FromMinutes(6)); // An expired execution lease never permits another Apply.
        await Assert.ThrowsAsync<InvalidOperationException>(() => Execute());
        Assert.Equal(1, gateway.Applies);
        var unregistered = await Reconcile();
        Assert.Equal("Unregistered", unregistered.RootState); Assert.Null(unregistered.Publication); await Counts(2, winner.Id);
        gateway.RootState = "PendingReceipt";
        var pending = await Reconcile();
        Assert.True(pending.HasUnresolvedIntent); Assert.Null(pending.Publication); await Counts(2, winner.Id);
        gateway.RootState = "Settled"; gateway.CorruptReceipt = true;
        await Assert.ThrowsAsync<ArgumentException>(() => Reconcile()); await Counts(2, winner.Id);
        gateway.CorruptReceipt = false;
        gateway.AfterInspect = () => sessions.RemoveAsync(actor.LoginBinding, null, default);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Reconcile()); await Counts(2, winner.Id);
        gateway.AfterInspect = null; await Login(actor);
        var reconciled = await Reconcile(); Assert.Equal("Applied", reconciled.Publication!.State);
        Assert.Equal(1, gateway.Applies);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Confirm(loser));
        await Counts(2, null);

        await SqlRefuses("UPDATE website_publication_plans SET state='Ready',settled_at_utc=NULL WHERE id=@id", renewed.Id);
        await SqlRefuses("DELETE FROM website_publication_plans WHERE id=@id", renewed.Id);
        await SqlRefuses("UPDATE website_publication_plans SET expires_at_utc=expires_at_utc+interval '1 second' WHERE id=@id", renewed.Id);
        await SqlRefuses("UPDATE website_publication_plans SET state='Registered',settled_at_utc=created_at_utc WHERE id=@id", loser.Id);
        await using (var db = new PlatformDbContext(options))
        {
            var migrations = db.Database.GetMigrations().ToArray();
            var planning = Assert.Single(migrations, name => name.EndsWith("_WebsitePublicationPlans", StringComparison.Ordinal));
            var planningIndex = Array.IndexOf(migrations, planning); Assert.True(planningIndex > 0);
            var error = await Assert.ThrowsAsync<PostgresException>(() => db.GetService<IMigrator>().MigrateAsync(migrations[planningIndex - 1]));
            Assert.Equal("P0001", error.SqlState); Assert.Contains("website_publication_plan_downgrade_requires_empty_history", error.MessageText, StringComparison.Ordinal);
            Assert.Contains(planning, await db.Database.GetAppliedMigrationsAsync());
            // EF Core 10 commits each migration separately. Empty later schemas can already be removed
            // before the history guard refuses this downgrade; explicitly restore them in this test database.
            Assert.Equal(migrations.Take(planningIndex + 1), await db.Database.GetAppliedMigrationsAsync());
            await db.Database.MigrateAsync();
            Assert.Equal(migrations, (await db.Database.GetAppliedMigrationsAsync()).ToArray());
        }
        await Counts(2, null);

        // Read the actual committed metadata, with production retries and a consistent snapshot.
        WebsitePublicationStatus originalStatus;
        await using (var db = new PlatformDbContext(options))
        {
            var status = await new WebsitePublicationRepository(db, clock).FindOwnedStatusAsync(actor, winner.SiteId, Auth, default);
            Assert.NotNull(status); originalStatus = status;
            Assert.False(status.HostBusy); Assert.NotNull(status.PublishedDraft); Assert.Equal(1, status.PublishedVersion);
            Assert.Equal(1, status.HostVersion); Assert.Equal(winner.Id, status.LatestPublication!.Id);
        }
        await Draft(winner.SiteId, "Replace", originalStatus.Draft.Version, "edited-after-publication.example");
        for (var index = 0; index < 3; index++) await Draft(Guid.NewGuid(), "Create", 0, $"page-{index}.example");
        var peerActor = actor with { Subject = "peer-reader", LoginBinding = BffSessionValidation.Binding(new string('d', 64)) };
        await Login(peerActor); var foreignStatusSite = Guid.NewGuid();
        await using (var db = new PlatformDbContext(options))
        {
            await new WebsiteDraftRepository(db, clock).WriteAsync(WebsiteDraftWrite.Create(peerActor, Guid.NewGuid(), "Create", 0,
                "peer site", runtime.ContentRootId, new(foreignStatusSite, runtime.Allocation, ["peer-page.example"])), [],
                ct => authorization.RequireAdministratorAsync(peerActor, ct), default);
        }
        var pageIds = new List<Guid>(); Guid? after = null;
        do
        {
            await using var db = new PlatformDbContext(options);
            var page = await new WebsitePublicationRepository(db, clock).ListOwnedDraftsAsync(actor, after, 2, Auth, default);
            Assert.InRange(page.Items.Count, 1, 2); pageIds.AddRange(page.Items.Select(item => item.SiteId)); after = page.NextAfter;
            Assert.True(pageIds.Count <= 512);
        } while (after is not null);
        Assert.Equal(pageIds.Count, pageIds.Distinct().Count()); Assert.DoesNotContain(foreignStatusSite, pageIds);
        await using (var db = new PlatformDbContext(options))
        {
            Assert.Equal(await db.WebsiteDrafts.CountAsync(row => row.OwnerSubject == actor.Subject && row.State == "Draft"), pageIds.Count);
            var repository = new WebsitePublicationRepository(db, clock);
            await Assert.ThrowsAsync<KeyNotFoundException>(() => repository.ListOwnedDraftsAsync(actor, foreignStatusSite, 2, Auth, default));
            Assert.Null(await repository.FindOwnedStatusAsync(peerActor, winner.SiteId, ct => authorization.RequireAdministratorAsync(peerActor, ct), default));
            var status = await repository.FindOwnedStatusAsync(actor, winner.SiteId, Auth, default); Assert.NotNull(status);
            Assert.Equal(WebsiteDraftWrite.SerializeSnapshot(originalStatus.PublishedDraft!), WebsiteDraftWrite.SerializeSnapshot(status.PublishedDraft!));
            Assert.Equal(originalStatus.PublishedVersion, status.PublishedVersion);
            Assert.Equal(originalStatus.Draft.Version + 1, status.Draft.Version);
            Assert.Equal("edited-after-publication.example", Assert.Single(status.Draft.Routing.Hostnames));
            Assert.DoesNotContain("edited-after-publication.example", status.PublishedDraft!.Routing.Hostnames);
            var newLogin = await repository.FindOwnedStatusAsync(otherLogin, winner.SiteId,
                ct => authorization.RequireAdministratorAsync(otherLogin, ct), default);
            Assert.NotNull(newLogin); Assert.Null(newLogin.LatestPublication); Assert.Null(newLogin.ActivePublication);
            var host = await db.WebsitePublicationHosts.SingleAsync(); var hostVersion = host.Version;
            host.Version += 100; // Caller-owned tracked edits must never be saved or detached by a read.
            _ = await repository.FindOwnedStatusAsync(actor, winner.SiteId, Auth, default);
            Assert.Equal(hostVersion, (await db.WebsitePublicationHosts.AsNoTracking().SingleAsync()).Version);
            Assert.Equal(EntityState.Modified, db.Entry(host).State);
        }
        await using (var db = new PlatformDbContext(options))
        {
            var checks = 0;
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => new WebsitePublicationRepository(db, clock)
                .FindOwnedStatusAsync(actor, winner.SiteId, async ct =>
                {
                    if (++checks == 2) identity.Administrator = false;
                    await Auth(ct);
                }, default));
            Assert.Equal(2, checks); Assert.Null(db.Database.CurrentTransaction);
        }
        identity.Administrator = true;
        WebsitePublicationView pendingStatus;
        await using (var db = new PlatformDbContext(options))
        {
            var current = (await new WebsitePublicationRepository(db, clock).FindOwnedStatusAsync(actor, winner.SiteId, Auth, default))!;
            var prepared = await Service(db).PrepareAsync(actor, Guid.NewGuid(), winner.SiteId, current.Draft.Version,
                current.PublishedVersion, current.HostVersion, "Publish", default);
            pendingStatus = await Service(db).ConfirmAsync(actor, prepared.Confirmation, true, default);
        }
        await using (var db = new PlatformDbContext(options))
        {
            var repository = new WebsitePublicationRepository(db, clock);
            var owned = (await repository.FindOwnedStatusAsync(actor, winner.SiteId, Auth, default))!;
            Assert.True(owned.HostBusy); Assert.Equal(pendingStatus.Id, owned.ActivePublication!.Id);
            var otherSession = (await repository.FindOwnedStatusAsync(otherLogin, winner.SiteId,
                ct => authorization.RequireAdministratorAsync(otherLogin, ct), default))!;
            Assert.True(otherSession.HostBusy); Assert.Null(otherSession.ActivePublication); Assert.Null(otherSession.LatestPublication);
            var peerStatus = (await repository.FindOwnedStatusAsync(peerActor, foreignStatusSite,
                ct => authorization.RequireAdministratorAsync(peerActor, ct), default))!;
            Assert.True(peerStatus.HostBusy); Assert.Null(peerStatus.ActivePublication); Assert.Null(peerStatus.LatestPublication);
            Assert.Equal(pendingStatus.Id, (await db.WebsitePublicationHosts.AsNoTracking().SingleAsync()).ActiveIntentId);
        }
        await using (var db = new PlatformDbContext(options))
        {
            var beforeJob = await db.OperationJobs.AsNoTracking().SingleAsync(row => row.Id == pendingStatus.Id);
            var beforeOutbox = await db.OutboxMessages.CountAsync(); var beforeAudit = await db.AuditEvents.CountAsync();
            var rejected = await Assert.ThrowsAsync<InvalidOperationException>(() => new JobRepository(db)
                .RequestCancellationAsync(pendingStatus.Id, actor.Subject, default));
            Assert.Equal("WEBSITE_PUBLICATION_DEDICATED_CANCEL_REQUIRED", rejected.Message);
            Assert.False(db.ChangeTracker.HasChanges());
            var afterJob = await db.OperationJobs.AsNoTracking().SingleAsync(row => row.Id == pendingStatus.Id);
            Assert.Equal(beforeJob.Version, afterJob.Version); Assert.Null(afterJob.CancelRequestedAtUtc);
            Assert.Equal(beforeOutbox, await db.OutboxMessages.CountAsync()); Assert.Equal(beforeAudit, await db.AuditEvents.CountAsync());
            Assert.Equal(pendingStatus.Id, (await db.WebsitePublicationHosts.AsNoTracking().SingleAsync()).ActiveIntentId);
        }
        await Cancel(pendingStatus);

        WebsitePublicationPlanning Service(PlatformDbContext db, WebsitePublicationPolicy? current = null) =>
            new(authorization, new WebsitePublicationRepository(db, clock), protector, current ?? policy);
        Task Auth(CancellationToken ct) => authorization.RequireAdministratorAsync(actor, ct);
        async Task Login(TerminalActor owner) => Assert.True(await sessions.CreateAsync(owner.LoginBinding, owner.Subject,
            new byte[] { 1 }, clock.GetUtcNow().AddHours(1), default));
        async Task Draft(Guid id, string action, long version, string name)
        {
            await using var db = new PlatformDbContext(options);
            await new WebsiteDraftRepository(db, clock).WriteAsync(WebsiteDraftWrite.Create(actor, Guid.NewGuid(), action, version, "签名计划站点",
                runtime.ContentRootId, new(id, runtime.Allocation, [name])), [], Auth, default);
        }
        async Task<WebsitePublicationPlanView> Prepare(Guid id, long version, Guid idempotency)
        { await using var db = new PlatformDbContext(options); return await Service(db).PrepareAsync(actor, idempotency, id, version, 0, 0, "Publish", default); }
        async Task<WebsitePublicationView> Confirm(WebsitePublicationPlanView approval, bool confirmed = true)
        { await using var db = new PlatformDbContext(options); return await Service(db).ConfirmAsync(actor, approval.Confirmation, confirmed, default); }
        async Task<WebsitePublicationView> Execute()
        {
            await using var db = new PlatformDbContext(options);
            return await new WebsitePublicationExecution(authorization, new WebsitePublicationRepository(db, clock), gateway, policy)
                .ExecuteConfirmedAsync(actor, winner.Id, winner.Version, default);
        }
        async Task<WebsitePublicationReconciliation> Reconcile()
        {
            await using var db = new PlatformDbContext(options);
            return await new WebsitePublicationExecution(authorization, new WebsitePublicationRepository(db, clock), gateway, policy)
                .ReconcileAsync(actor, winner.Id, default);
        }
        async Task<WebsitePublicationRegistrationView> Resolve(WebsitePublicationPlanView approval)
        { await using var db = new PlatformDbContext(options); return await Service(db).ResolveAsync(actor, approval.Confirmation, default); }
        async Task<WebsitePublicationView?> TryConfirm(WebsitePublicationPlanView approval)
        { try { return await Confirm(approval); } catch (InvalidOperationException error) when (error.Message == "WEBSITE_PUBLICATION_HOST_BUSY") { return null; } }
        async Task Cancel(WebsitePublicationView view)
        { await using var db = new PlatformDbContext(options); await new WebsitePublicationRepository(db, clock).CancelQueuedAsync(actor, view.Id, view.Version, Auth, default); }
        async Task<Guid> KeyOf(Guid id)
        { await using var db = new PlatformDbContext(options); return (await db.WebsitePublicationPlans.SingleAsync(row => row.Id == id)).IdempotencyKey; }
        async Task<WebsitePublicationView> DelayConfirm()
        {
            await using var db = new PlatformDbContext(options); var checks = 0;
            return await new WebsitePublicationRepository(db, clock).ConfirmAsync(actor, protector.Verify(renewed.Confirmation), runtime, [], async ct =>
            { await Auth(ct); if (++checks == 2) { entered.SetResult(); await release.Task.WaitAsync(TimeSpan.FromSeconds(15), ct); } }, default);
        }
        async Task Counts(int jobs, Guid? active)
        {
            await using var db = new PlatformDbContext(options);
            Assert.Equal(jobs, await db.OperationJobs.CountAsync()); Assert.Equal(jobs, await db.WebsitePublicationIntents.CountAsync());
            Assert.Equal(jobs, await db.OutboxMessages.CountAsync(row => row.MessageType == "WebsitePublicationRequested"));
            var host = await db.WebsitePublicationHosts.SingleAsync(); Assert.Equal(active, host.ActiveIntentId);
            if (jobs == 0) { Assert.Equal(0, host.Version); Assert.Null(host.RuntimeInstanceId); }
        }
        async Task RequireBlockedResolution()
        {
            using var bound = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await using var native = new NpgsqlConnection(connection.ConnectionString); await native.OpenAsync(bound.Token);
            await using var command = new NpgsqlCommand("""
                SELECT EXISTS (SELECT 1 FROM pg_locks WHERE locktype='advisory' AND NOT granted
                  AND database=(SELECT oid FROM pg_database WHERE datname=current_database())
                  AND classid=0 AND objid=41307401 AND objsubid=1)
                """, native);
            while (!(bool)(await command.ExecuteScalarAsync(bound.Token))!) await Task.Delay(20, bound.Token);
        }
        async Task SqlRefuses(string text, Guid id)
        {
            await using var native = new NpgsqlConnection(connection.ConnectionString); await native.OpenAsync();
            await using var command = new NpgsqlCommand(text, native); command.Parameters.AddWithValue("id", id);
            var error = await Assert.ThrowsAsync<PostgresException>(() => command.ExecuteNonQueryAsync()); Assert.Equal("P0001", error.SqlState);
        }
    }

    private sealed class Clock : TimeProvider
    {
        private DateTimeOffset _now = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => _now;
        internal void Advance(TimeSpan span) => _now += span;
    }
    private sealed class LostResponseGateway : IWebsitePublicationGateway
    {
        internal int Applies { get; private set; }
        internal string RootState { get; set; } = "Unregistered";
        internal bool CorruptReceipt { get; set; }
        internal Func<WebsitePublicationDispatch, Task>? BeforeApply { get; set; }
        internal Func<Task>? AfterInspect { get; set; }
        public async Task<WebsitePublicationReceipt> ApplyAsync(WebsitePublicationDispatch dispatch, CancellationToken token)
        {
            token.ThrowIfCancellationRequested(); Applies++;
            if (BeforeApply is not null) await BeforeApply(dispatch);
            throw new IOException("Synthetic lost host response; actual Root work is not claimed.");
        }
        public async Task<WebsitePublicationRootObservation> InspectAsync(WebsitePublicationDispatch dispatch, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (AfterInspect is not null) await AfterInspect();
            var receipt = RootState == "Unregistered" ? null : new WebsitePublicationReceipt(dispatch.OperationId,
                dispatch.Runtime.InstanceId, dispatch.PreviousGeneration, CorruptReceipt ? new('0', 64) : dispatch.TargetGeneration,
                dispatch.Runtime.TopologySha256, "Applied");
            return new(RootState, RootState == "PendingReceipt", RootState == "PendingReceipt" ? "Target" : "NotObserved", receipt);
        }
    }
    private sealed class Directory(Clock clock) : IPrivilegedIdentityDirectory
    {
        internal bool Administrator { get; set; } = true;
        public Task<CurrentUserDto> ResolveForPrivilegedActionAsync(string subject, string? name, CancellationToken token)
        { token.ThrowIfCancellationRequested(); return Task.FromResult(new CurrentUserDto(subject, name, [], Administrator, clock.GetUtcNow().AddHours(1))); }
    }
}
