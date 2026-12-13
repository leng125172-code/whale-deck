using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using WhaleDeck.Application.Models;
using WhaleDeck.Application.Sites;
using WhaleDeck.Domain.Entities;
using WhaleDeck.Infrastructure.Persistence;

namespace WhaleDeck.IntegrationTests;

public sealed class WebsiteDraftPostgresFactAttribute : FactAttribute
{
    public WebsiteDraftPostgresFactAttribute()
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WHALEDECK_NATIVE_SITE_DRAFT_CONNECTION")))
            Skip = "Requires a dedicated application-owned website draft PostgreSQL database; not a mocked pass.";
    }
}

public sealed class NativeWebsiteDraftRepositoryTests
{
    [WebsiteDraftPostgresFact]
    public async Task DraftsPersistAtomicallyWithReplayIsolationConflictsAndImmutableHistory()
    {
        var connection = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("WHALEDECK_NATIVE_SITE_DRAFT_CONNECTION"));
        if (connection.Database is null || !Regex.IsMatch(connection.Database, "^wdv_sites_[a-f0-9]{16}$") || connection.Username == "postgres")
            throw new InvalidOperationException("Website drafts require their dedicated non-superuser database namespace.");
        var options = new DbContextOptionsBuilder<PlatformDbContext>().UseNpgsql(connection.ConnectionString).Options;
        await using (var roleConnection = new NpgsqlConnection(connection.ConnectionString))
        {
            await roleConnection.OpenAsync();
            await using var roleCommand = new NpgsqlCommand("""
                SELECT r.rolsuper, r.rolcreatedb, r.rolcreaterole, r.rolreplication,
                       pg_get_userbyid(d.datdba) = current_user
                FROM pg_roles r CROSS JOIN pg_database d WHERE r.rolname = current_user AND d.datname = current_database()
                """, roleConnection);
            await using var reader = await roleCommand.ExecuteReaderAsync();
            Assert.True(await reader.ReadAsync());
            for (var index = 0; index < 4; index++) Assert.False(reader.GetBoolean(index));
            Assert.True(reader.GetBoolean(4));
        }
        await using (var db = new PlatformDbContext(options))
        {
            await db.Database.MigrateAsync();
            Assert.False(db.Database.HasPendingModelChanges());
            Assert.Empty(await db.WebsiteDrafts.ToArrayAsync());
            Assert.Equal(0, (await db.WebsiteCatalogStates.SingleAsync()).Revision);
        }
        var owner = Actor("owner");
        var siteId = Guid.NewGuid();
        var create = Write(owner, siteId, "Create", 0, "采购说明站点", "Example.COM.");
        var first = await Save(create);
        Assert.False(first.Replayed); Assert.Equal("Draft", first.Draft.State);
        Assert.Equal(1, first.Draft.Version); Assert.Equal(1, first.Draft.CatalogRevision);
        Assert.Equal("example.com", Assert.Single(first.Draft.Routing.Hostnames));
        var initialReplay = await Save(create);
        Assert.True(initialReplay.Replayed); Assert.Equal(first.RevisionId, initialReplay.RevisionId); Same(first.Draft, initialReplay.Draft);

        var replace = Write(owner, siteId, "Replace", 1, "中文站点第二版", "example.com");
        var second = await Save(replace);
        Assert.Equal(2, second.Draft.Version); Assert.Equal(2, second.Draft.CatalogRevision);
        Assert.Equal(first.Draft.CreatedAtUtc, second.Draft.CreatedAtUtc);
        var oldReplay = await Save(create);
        Assert.True(oldReplay.Replayed); Same(first.Draft, oldReplay.Draft);
        await using (var db = new PlatformDbContext(options))
        {
            var repository = new WebsiteDraftRepository(db, TimeProvider.System);
            Same(second.Draft, (await repository.FindOwnedAsync(owner.Subject, siteId, default))!);
            Same(first.Draft, (await repository.FindRevisionOwnedAsync(owner.Subject, siteId, 1, default))!);
            Assert.Single(await repository.ListOwnedAsync(owner.Subject, 100, default));
            Assert.Null(await repository.FindOwnedAsync("peer", siteId, default));
            Assert.Null(await repository.FindRevisionOwnedAsync("peer", siteId, 1, default));
            Assert.Empty(await repository.ListOwnedAsync("peer", 100, default));
            var resource = await db.ManagedResources.SingleAsync(row => row.Id == siteId);
            Assert.Equal("Website", resource.ResourceType); Assert.Equal("WebsiteDraft", resource.Source);
            Assert.Equal("Managed", resource.ProtectionLevel); Assert.Equal(2, resource.Version);
            Assert.Equal(second.Draft.DisplayName, resource.DisplayName);
            Assert.Equal(0, await db.OperationJobs.CountAsync()); Assert.Equal(0, await db.OutboxMessages.CountAsync());
        }
        await Assert.ThrowsAsync<InvalidOperationException>(() => Save(Write(Actor("peer"), siteId, "Replace", 2, "越权", "example.com")));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Save(Write(owner, siteId, "Replace", 1, "旧版本", "example.com")));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Save(WebsiteDraftWrite.Create(owner, create.IdempotencyKey,
            "Create", 0, "改变旧请求", "whaledeck.files.sites", create.Routing)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Save(WebsiteDraftWrite.Create(owner with { LoginBinding = new string('b', 64) },
            create.IdempotencyKey, "Create", 0, create.DisplayName, create.ContentRootId, create.Routing)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Save(WebsiteDraftWrite.Create(owner, Guid.NewGuid(),
            "Replace", 2, "不能隐式搬目录", "another.registered.root", replace.Routing)));
        await Assert.ThrowsAsync<ArgumentException>(() => Save(Write(Actor("peer"), Guid.NewGuid(), "Create", 0, "冲突别名", "EXAMPLE.com.")));
        var blocked = Write(owner, Guid.NewGuid(), "Create", 0, "受保护端口", "protected.example", 18999);
        await Assert.ThrowsAsync<ArgumentException>(() => Save(blocked, [new("0.0.0.0", 18999)]));
        await AssertCatalog(2, 1, 2);

        // Two independent contexts reserve the same host route. Exactly one transaction wins.
        var race = await Task.WhenAll(Attempt(Write(Actor("race-a"), Guid.NewGuid(), "Create", 0, "并发甲", "race.example", 18111)),
            Attempt(Write(Actor("race-b"), Guid.NewGuid(), "Create", 0, "并发乙", "RACE.example.", 18111)));
        Assert.Single(race, result => result is not null);
        await AssertCatalog(3, 2, 3);
        // The same request concurrently repeated creates only one durable response revision.
        var duplicate = Write(owner, Guid.NewGuid(), "Create", 0, "幂等并发", "duplicate.example", 18112);
        var duplicated = await Task.WhenAll(Save(duplicate), Save(duplicate));
        Assert.Equal(duplicated[0].RevisionId, duplicated[1].RevisionId);
        Assert.Single(duplicated, result => result.Replayed); Assert.Single(duplicated, result => !result.Replayed);
        await AssertCatalog(4, 3, 4);

        // A real insert failure occurs after the row/resource/epoch updates, exercising transaction rollback.
        await using (var db = new PlatformDbContext(options))
            await db.Database.ExecuteSqlRawAsync("""
                CREATE FUNCTION wdv_website_fail_revision() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN IF NEW.snapshot_json LIKE '%atomic-fail-marker%' THEN
                    RAISE EXCEPTION 'wdv_website_expected_atomic_failure' USING ERRCODE = '23514'; END IF; RETURN NEW; END $$;
                CREATE TRIGGER wdv_website_fail_revision_guard BEFORE INSERT ON website_draft_revisions
                    FOR EACH ROW EXECUTE FUNCTION wdv_website_fail_revision();
                """);
        await Assert.ThrowsAsync<DbUpdateException>(() => Save(Write(owner, siteId, "Replace", 2, "atomic-fail-marker", "changed.example")));
        await using (var db = new PlatformDbContext(options))
        {
            Same(second.Draft, (await new WebsiteDraftRepository(db, TimeProvider.System).FindOwnedAsync(owner.Subject, siteId, default))!);
            Assert.Equal(second.Draft.DisplayName, (await db.ManagedResources.SingleAsync(row => row.Id == siteId)).DisplayName);
            Assert.Equal("example.com", (await db.WebsiteDraftHostnames.SingleAsync(row => row.SiteId == siteId)).Name);
            await db.Database.ExecuteSqlRawAsync("DROP TRIGGER wdv_website_fail_revision_guard ON website_draft_revisions; DROP FUNCTION wdv_website_fail_revision();");
        }
        await AssertCatalog(4, 3, 4);
        await using (var db = new PlatformDbContext(options))
        {
            var oldRow = await db.WebsiteDraftRevisions.AsNoTracking().SingleAsync(row => row.Id == first.RevisionId);
            var error = await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE website_draft_revisions SET trace_id = 'changed' WHERE id = {first.RevisionId}"));
            Assert.Equal(PostgresErrorCodes.CheckViolation, error.SqlState);
            error = await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE website_drafts SET owner_subject = 'peer', version = version + 1, catalog_revision = catalog_revision + 10 WHERE id = {siteId}"));
            Assert.Equal(PostgresErrorCodes.CheckViolation, error.SqlState);
            error = await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlInterpolatedAsync(
                $"DELETE FROM website_drafts WHERE id = {siteId}"));
            Assert.Equal(PostgresErrorCodes.CheckViolation, error.SqlState);
            Assert.Equal(oldRow.SnapshotSha256, (await db.WebsiteDraftRevisions.AsNoTracking().SingleAsync(row => row.Id == first.RevisionId)).SnapshotSha256);
        }
        // Current typed bindings cannot silently drift from the immutable revision even after raw SQL damage.
        await using (var db = new PlatformDbContext(options))
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE website_draft_hostnames SET name = 'damaged.example' WHERE site_id = {siteId}");
        await using (var db = new PlatformDbContext(options))
            Assert.Equal("WEBSITE_DRAFT_CATALOG_INCONSISTENT", (await Assert.ThrowsAsync<InvalidOperationException>(() =>
                new WebsiteDraftRepository(db, TimeProvider.System).FindOwnedAsync(owner.Subject, siteId, default))).Message);
        await using (var db = new PlatformDbContext(options))
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE website_draft_hostnames SET name = 'example.com' WHERE site_id = {siteId}");

        var removed = await Save(Write(owner, siteId, "DeleteDraft", 2, second.Draft.DisplayName, "example.com"));
        Assert.Equal("DeletedDraft", removed.Draft.State); Assert.Equal(3, removed.Draft.Version);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Save(Write(owner, siteId, "Replace", 3, "不能复活", "example.com")));
        await using (var db = new PlatformDbContext(options))
        {
            var repository = new WebsiteDraftRepository(db, TimeProvider.System);
            Assert.DoesNotContain(await repository.ListOwnedAsync(owner.Subject, 100, default), row => row.SiteId == siteId);
            Same(first.Draft, (await repository.FindRevisionOwnedAsync(owner.Subject, siteId, 1, default))!);
        }
        var reused = await Save(Write(Actor("new-owner"), Guid.NewGuid(), "Create", 0, "释放后的绑定", "example.com"));
        Assert.Equal(6, reused.Draft.CatalogRevision); Assert.Equal("Draft", reused.Draft.State);
        await AssertCatalog(6, 4, 6);
        // The formal Down path must refuse to erase durable site drafts/history.
        await using (var db = new PlatformDbContext(options))
        {
            var migrations = db.Database.GetMigrations().ToArray();
            Assert.EndsWith("_WebsiteDraftCatalog", migrations[^1], StringComparison.Ordinal);
            var error = await Assert.ThrowsAsync<PostgresException>(() => db.GetService<IMigrator>().MigrateAsync(migrations[^2]));
            Assert.Contains("website_draft_downgrade_requires_empty_tables", error.MessageText);
            Assert.Contains(migrations[^1], await db.Database.GetAppliedMigrationsAsync());
        }
        await AssertCatalog(6, 4, 6);

        async Task<WebsiteDraftWriteResult> Save(WebsiteDraftWrite command, IReadOnlyList<SiteListener>? protectedListeners = null)
        {
            await using var db = new PlatformDbContext(options);
            return await new WebsiteDraftRepository(db, TimeProvider.System).WriteAsync(command, protectedListeners ?? [], default);
        }
        async Task<WebsiteDraftWriteResult?> Attempt(WebsiteDraftWrite command)
        {
            try { return await Save(command); }
            catch (ArgumentException) { return null; }
        }
        async Task AssertCatalog(long epoch, int sites, int revisions)
        {
            await using var db = new PlatformDbContext(options);
            Assert.Equal(epoch, (await db.WebsiteCatalogStates.SingleAsync()).Revision);
            Assert.Equal(sites, await db.WebsiteDrafts.CountAsync());
            Assert.Equal(revisions, await db.WebsiteDraftRevisions.CountAsync());
            Assert.Equal(sites, await db.ManagedResources.CountAsync(row => row.Source == "WebsiteDraft"));
            Assert.Equal(0, await db.OperationJobs.CountAsync()); Assert.Equal(0, await db.OutboxMessages.CountAsync());
        }
    }

    private static TerminalActor Actor(string subject) => new(subject, null, [], new string('a', 64), "native-site-draft", null);
    private static WebsiteDraftWrite Write(TerminalActor actor, Guid id, string action, long version, string name, string hostname, int port = 18080) =>
        WebsiteDraftWrite.Create(actor, Guid.NewGuid(), action, version, name, "whaledeck.files.sites", new(id, [new("0.0.0.0", port)], [hostname]));
    private static void Same(WebsiteDraftSnapshot expected, WebsiteDraftSnapshot actual) =>
        Assert.Equal(WebsiteDraftWrite.SerializeSnapshot(expected), WebsiteDraftWrite.SerializeSnapshot(actual));
}
