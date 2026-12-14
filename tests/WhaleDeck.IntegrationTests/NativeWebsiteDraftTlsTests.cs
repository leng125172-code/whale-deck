using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using WhaleDeck.Application.Models;
using WhaleDeck.Application.Services;
using WhaleDeck.Application.Sites;
using WhaleDeck.Domain.Entities;
using WhaleDeck.Infrastructure.Agent;
using WhaleDeck.Infrastructure.Persistence;

namespace WhaleDeck.IntegrationTests;

public sealed class WebsiteDraftTlsPostgresFactAttribute : FactAttribute
{
    public WebsiteDraftTlsPostgresFactAttribute()
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WHALEDECK_NATIVE_DRAFT_TLS_CONNECTION")))
            Skip = "Requires a dedicated non-superuser PostgreSQL database for fixed certificate draft revisions.";
    }
}

public sealed class NativeWebsiteDraftTlsTests
{
    [WebsiteDraftTlsPostgresFact]
    public async Task FixedCertificateDraftsPreserveHttpHistoryAndRejectStaleKeysPublicationAndConcurrentReplacement()
    {
        var connection = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("WHALEDECK_NATIVE_DRAFT_TLS_CONNECTION"));
        if (connection.Database is null || !Regex.IsMatch(connection.Database, "^wdv_tls_[a-f0-9]{16}$") || connection.Username == "postgres")
            throw new InvalidOperationException("Draft TLS tests require their dedicated application-owned database.");
        var options = new DbContextOptionsBuilder<PlatformDbContext>().UseNpgsql(connection.ConnectionString).Options;
        await using (var role = new NpgsqlConnection(connection.ConnectionString))
        {
            await role.OpenAsync();
            await using var sql = new NpgsqlCommand("SELECT NOT (rolsuper OR rolcreatedb OR rolcreaterole OR rolreplication) FROM pg_roles WHERE rolname=current_user", role);
            Assert.True((bool)(await sql.ExecuteScalarAsync())!);
        }
        var actor = new TerminalActor("tls-owner", null, [], BffSessionValidation.Binding(new string('a', 64)), "draft-tls-native", null);
        var oldId = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow; now = new(now.UtcTicks - now.UtcTicks % 10, TimeSpan.Zero);
        var oldWrite = WebsiteDraftWrite.Create(actor, Guid.NewGuid(), "Create", 0, "旧HTTP站点", "sites",
            new(oldId, [new("127.0.0.1", 19080)], ["old.example"]));
        var oldSnapshot = new WebsiteDraftSnapshot(oldId, oldWrite.DisplayName, "sites", oldWrite.Routing, 1, 1, "Draft", now, now);
        var oldJson = WebsiteDraftWrite.SerializeSnapshot(oldSnapshot);
        string previous;
        await using (var db = new PlatformDbContext(options))
        {
            var migrations = db.Database.GetMigrations().ToArray();
            var index = Array.FindIndex(migrations, name => name.EndsWith("_WebsiteDraftTlsSelection", StringComparison.Ordinal));
            Assert.True(index > 0); previous = migrations[index - 1];
            await db.GetService<IMigrator>().MigrateAsync(previous);
            await using (var transaction = await db.Database.BeginTransactionAsync())
            {
                var externalId = "site:" + oldId.ToString("N"); var revisionId = Guid.NewGuid(); var sha = WebsiteDraftWrite.Hash(oldJson); var labels = "{}";
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO managed_resources(id,resource_type,external_id,display_name,protection_level,source,last_seen_at_utc,version,labels_json)
                        VALUES ({oldId},'Website',{externalId},{oldWrite.DisplayName},'Managed','WebsiteDraft',{now},1,CAST({labels} AS jsonb));
                    INSERT INTO website_drafts(id,owner_subject,content_root_id,display_name,is_default,state,version,catalog_revision,created_at_utc,updated_at_utc)
                        VALUES ({oldId},{actor.Subject},'sites',{oldWrite.DisplayName},false,'Draft',1,1,{now},{now});
                    INSERT INTO website_draft_listeners(site_id,address,port) VALUES ({oldId},'127.0.0.1',19080);
                    INSERT INTO website_draft_hostnames(site_id,name) VALUES ({oldId},'old.example');
                    INSERT INTO website_draft_revisions(id,site_id,idempotency_key,actor_subject,login_binding,trace_id,action,
                        previous_version,site_version,catalog_revision,request_sha256,snapshot_json,snapshot_sha256,created_at_utc)
                        VALUES ({revisionId},{oldId},{oldWrite.IdempotencyKey},{actor.Subject},{actor.LoginBinding},{actor.TraceId},'Create',
                            0,1,1,{oldWrite.RequestSha256},{oldJson},{sha},{now});
                    UPDATE website_catalog_state SET revision=1 WHERE id=1;
                    """);
                await transaction.CommitAsync();
            }
            await db.Database.MigrateAsync(); Assert.False(db.Database.HasPendingModelChanges());
            var read = await new WebsiteDraftRepository(db, TimeProvider.System).FindOwnedAsync(actor.Subject, oldId, default);
            Assert.Equal(oldJson, WebsiteDraftWrite.SerializeSnapshot(read!));
            Assert.Equal(oldJson, (await db.WebsiteDraftRevisions.AsNoTracking().SingleAsync()).SnapshotJson);
        }
        var keyDirectory = new DirectoryInfo(Path.Combine(Path.GetTempPath(), "wd-draft-tls-keys-" + Guid.NewGuid().ToString("N")));
        keyDirectory.Create(); if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(keyDirectory.FullName, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        try
        {
            var protector = new WebsiteCertificateKeyProtector(DataProtectionProvider.Create(keyDirectory));
            var certId = Guid.NewGuid(); var peerCert = Guid.NewGuid(); var site = Guid.NewGuid();
            SiteListener http = new("127.0.0.1", 18080), https = new("127.0.0.1", 18443);
            var routing = new StaticSiteDefinition(site, [http, https], ["one.example", "alias.example"]);
            var cert = await SaveCertificate(actor.Subject, certId, 0, ["one.example", "alias.example"]);
            await SaveCertificate("peer", peerCert, 0, ["one.example", "alias.example"]);
            var reversibleSite = Guid.NewGuid(); var reversibleSocket = new SiteListener("127.0.0.1", 19243);
            var reversibleRouting = new StaticSiteDefinition(reversibleSite, [reversibleSocket], ["one.example"]);
            var withTls = await Save(WebsiteDraftWrite.Create(actor, Guid.NewGuid(), "Create", 0, "可停用HTTPS的草稿", "sites",
                reversibleRouting, new(certId, 1, [reversibleSocket])));
            Assert.NotNull(withTls.Draft.Tls);
            var withoutTls = await Save(WebsiteDraftWrite.Create(actor, Guid.NewGuid(), "Replace", 1, "改用HTTP的草稿", "sites", reversibleRouting));
            Assert.Null(withoutTls.Draft.Tls);
            await using (var db = new PlatformDbContext(options))
            {
                Assert.False(await db.WebsiteDrafts.AnyAsync(row => row.CertificateId != null));
                Assert.False(await db.WebsiteDraftListeners.AnyAsync(row => row.UsesTls));
                var error = await Assert.ThrowsAsync<PostgresException>(() => db.GetService<IMigrator>().MigrateAsync(previous));
                Assert.Contains("website_draft_tls_downgrade_requires_empty_history", error.MessageText, StringComparison.Ordinal);
                Same(withTls.Draft, (await new WebsiteDraftRepository(db, TimeProvider.System, protector)
                    .FindRevisionOwnedAsync(actor.Subject, reversibleSite, 1, default))!);
            }
            await Save(WebsiteDraftWrite.Create(actor, Guid.NewGuid(), "DeleteDraft", 2, withoutTls.Draft.DisplayName, "sites", reversibleRouting));
            var firstWrite = WebsiteDraftWrite.Create(actor, Guid.NewGuid(), "Create", 0, "HTTPS草稿", "sites", routing, new(certId, 1, [https]));
            var first = await Save(firstWrite);
            Assert.Equal(1, first.Draft.Tls!.CertificateVersion);
            Assert.Equal([https], first.Draft.Tls.Listeners);
            Assert.False(first.Replayed);
            var replay = await Save(firstWrite); Assert.True(replay.Replayed); Same(first.Draft, replay.Draft);
            await using (var db = new PlatformDbContext(options))
            {
                var drafts = new WebsiteDraftRepository(db, TimeProvider.System, protector);
                Same(first.Draft, (await drafts.FindOwnedAsync(actor.Subject, site, default))!);
                Assert.Null(await drafts.FindOwnedAsync("peer", site, default));
                Assert.Equal(2, (await drafts.ListOwnedAsync(actor.Subject, 20, default)).Count);
                var rows = await db.WebsiteDraftListeners.AsNoTracking().Where(row => row.SiteId == site).ToArrayAsync();
                Assert.Single(rows, row => row.UsesTls && row.Port == https.Port);
                Assert.Single(rows, row => !row.UsesTls && row.Port == http.Port);
                Assert.DoesNotContain("PRIVATE KEY", (await db.WebsiteDraftRevisions.AsNoTracking().SingleAsync(row => row.Id == first.RevisionId)).SnapshotJson, StringComparison.Ordinal);
            }
            foreach (var reference in new[] { new WebsiteDraftTlsChange(peerCert, 1, [https]), new(certId, 2, [https]), new(Guid.NewGuid(), 1, [https]) })
                await Assert.ThrowsAsync<InvalidOperationException>(() => Save(WebsiteDraftWrite.Create(actor, Guid.NewGuid(), "Replace", 1, "拒绝", "sites", routing, reference)));
            await Assert.ThrowsAsync<InvalidOperationException>(() => Save(WebsiteDraftWrite.Create(actor, Guid.NewGuid(), "Replace", 1, "错误域名", "sites",
                routing with { Hostnames = ["wrong.example"] }, new(certId, 1, [https]))));
            var corruptRequest = WebsiteDraftWrite.Create(actor, Guid.NewGuid(), "Replace", 1, "密钥不可用", "sites", routing, new(certId, 1, [https]));
            byte[] originalKey;
            await using (var db = new PlatformDbContext(options))
            {
                var row = await db.WebsiteCertificates.SingleAsync(row => row.Id == certId);
                originalKey = row.ProtectedKey!.ToArray(); row.ProtectedKey = [1, 2, 3]; await db.SaveChangesAsync();
            }
            Assert.True((await Save(firstWrite)).Replayed);
            await Assert.ThrowsAsync<InvalidOperationException>(() => Save(corruptRequest));
            await using (var db = new PlatformDbContext(options))
            {
                var row = await db.WebsiteCertificates.SingleAsync(row => row.Id == certId);
                row.ProtectedKey = originalKey; await db.SaveChangesAsync();
            }
            var expired = new TestClock(cert.Certificate.Information.NotAfterUtc);
            await Assert.ThrowsAsync<InvalidOperationException>(() => Save(corruptRequest, clock: expired));
            var early = new TestClock(cert.Certificate.Information.NotBeforeUtc.AddSeconds(-1));
            await Assert.ThrowsAsync<InvalidOperationException>(() => Save(corruptRequest, clock: early));
            var late = new TestClock(DateTimeOffset.UtcNow); var calls = 0;
            await Assert.ThrowsAsync<InvalidOperationException>(() => Save(corruptRequest, _ =>
            { if (++calls == 2) late.Now = cert.Certificate.Information.NotAfterUtc; return Task.CompletedTask; }, late));
            calls = 0;
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Save(corruptRequest, _ =>
            { if (++calls == 2) throw new UnauthorizedAccessException(); return Task.CompletedTask; }));
            WebsitePublicationCommand? publication = null;
            WebsitePublicationPlan? frozenPlan = null;
            await using (var db = new PlatformDbContext(options))
            {
                Assert.Equal(1, (await db.WebsiteDrafts.AsNoTracking().SingleAsync(row => row.Id == site)).Version);
                Assert.Equal(5, await db.WebsiteDraftRevisions.CountAsync());
                var binding = WebsiteRuntimeBinding.Create("site-runtime", "sites", new string('a', 64),
                    StaticSiteRuntimePlan.CreateAllocated(StaticSiteConfiguration.Create([], []), [http, https]).TopologySha256, [http, https]);
                publication = WebsitePublicationCommand.Create(actor, Guid.NewGuid(), site, 1, 0, 0, "Publish", binding);
                var publisher = new WebsitePublicationRepository(db, TimeProvider.System, protector);
                frozenPlan = await publisher.PrepareAsync(publication, [], _ => Task.CompletedTask, default);
                var approved = WebsitePublicationApproval.Read(frozenPlan);
                Assert.Equal(JsonSerializer.Serialize(first.Draft.Tls), JsonSerializer.Serialize(approved.Tls));
                var replayedPlan = await publisher.PrepareAsync(publication, [], _ => Task.CompletedTask, default);
                Assert.Equal(frozenPlan.PlanJson, replayedPlan.PlanJson); Assert.Equal(frozenPlan.ExpiresAtUtc, replayedPlan.ExpiresAtUtc);
                var claims = new WebsitePublicationPlanClaims(frozenPlan.Id, actor.Subject, actor.LoginBinding!, frozenPlan.PlanSha256, frozenPlan.ExpiresAtUtc);
                var signer = new WebsitePublicationPlanProtector(DataProtectionProvider.Create(keyDirectory));
                Assert.Equal(claims, signer.Verify(signer.Sign(claims)));
                Assert.Equal("WEBSITE_HTTPS_PUBLICATION_UNAVAILABLE", (await Assert.ThrowsAsync<InvalidOperationException>(() =>
                    publisher.ConfirmAsync(actor, claims, binding, [], _ => Task.CompletedTask, default))).Message);
                var direct = WebsitePublicationCommand.Create(actor, Guid.NewGuid(), site, 1, 0, 0, "Publish", binding);
                Assert.Equal("WEBSITE_HTTPS_PUBLICATION_UNAVAILABLE", (await Assert.ThrowsAsync<InvalidOperationException>(() =>
                    publisher.EnqueueAsync(direct, [], _ => Task.CompletedTask, default))).Message);
                Assert.Equal(0, await db.OperationJobs.CountAsync()); Assert.Equal(0, await db.OutboxMessages.CountAsync());
                Assert.Equal(1, await db.WebsitePublicationPlans.CountAsync());
                Assert.Null((await db.WebsitePublicationHosts.AsNoTracking().SingleAsync()).ActiveIntentId);
                var badOwner = await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlInterpolatedAsync(
                    $"UPDATE website_drafts SET certificate_id={peerCert},version=version+1,catalog_revision=catalog_revision+1 WHERE id={site}"));
                Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, badOwner.SqlState);
                var badFlag = await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlInterpolatedAsync(
                    $"UPDATE website_draft_listeners SET uses_tls=false WHERE site_id={site}"));
                Assert.Equal(PostgresErrorCodes.CheckViolation, badFlag.SqlState);
            }
            var planClock = new TestClock(DateTimeOffset.UtcNow); calls = 0;
            var expiringCommand = WebsitePublicationCommand.Create(actor, Guid.NewGuid(), site, 1, 0, 0, "Publish", publication.Runtime);
            await using (var db = new PlatformDbContext(options))
            {
                var error = await Assert.ThrowsAsync<InvalidOperationException>(() => new WebsitePublicationRepository(db, planClock, protector)
                    .PrepareAsync(expiringCommand, [], _ =>
                    { if (++calls == 2) planClock.Now = cert.Certificate.Information.NotAfterUtc; return Task.CompletedTask; }, default));
                Assert.Equal("WEBSITE_CERTIFICATE_EXPIRED", error.Message);
                Assert.False(await db.WebsitePublicationPlans.AnyAsync(row => row.Id == expiringCommand.Id));
            }
            calls = 0;
            await using (var db = new PlatformDbContext(options))
            {
                await Assert.ThrowsAsync<UnauthorizedAccessException>(() => new WebsitePublicationRepository(db, TimeProvider.System, protector)
                    .PrepareAsync(expiringCommand, [], _ =>
                    { if (++calls == 2) throw new UnauthorizedAccessException(); return Task.CompletedTask; }, default));
                Assert.False(await db.WebsitePublicationPlans.AnyAsync(row => row.Id == expiringCommand.Id));
            }
            var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var replacement = SaveCertificate(actor.Subject, certId, 1, ["one.example", "alias.example"], async cancellation =>
            { held.TrySetResult(); await release.Task.WaitAsync(TimeSpan.FromSeconds(10), cancellation); });
            await held.Task.WaitAsync(TimeSpan.FromSeconds(10));
            var waitName = "wd_tls_draft_" + Guid.NewGuid().ToString("N");
            var stale = Save(corruptRequest, applicationName: waitName);
            try { await RequireBlocked(waitName); Assert.False(stale.IsCompleted); }
            finally { release.TrySetResult(); }
            await replacement;
            await Assert.ThrowsAsync<InvalidOperationException>(() => stale);
            await using (var db = new PlatformDbContext(options))
            {
                var publisher = new WebsitePublicationRepository(db, TimeProvider.System, protector);
                var replayedPlan = await publisher.PrepareAsync(publication, [], _ => Task.CompletedTask, default);
                Assert.Equal(frozenPlan!.PlanJson, replayedPlan.PlanJson); Assert.Equal(frozenPlan.ExpiresAtUtc, replayedPlan.ExpiresAtUtc);
                var claims = new WebsitePublicationPlanClaims(frozenPlan.Id, actor.Subject, actor.LoginBinding!, frozenPlan.PlanSha256, frozenPlan.ExpiresAtUtc);
                var error = await Assert.ThrowsAsync<InvalidOperationException>(() => publisher.ConfirmAsync(actor, claims, publication.Runtime,
                    [], _ => Task.CompletedTask, default));
                Assert.Equal("WEBSITE_DRAFT_CERTIFICATE_UNAVAILABLE", error.Message);
                Assert.Equal("Ready", (await db.WebsitePublicationPlans.AsNoTracking().SingleAsync(row => row.Id == frozenPlan.Id)).State);
                Assert.Null((await db.WebsitePublicationHosts.AsNoTracking().SingleAsync()).ActiveIntentId);
            }
            replay = await Save(firstWrite); Assert.True(replay.Replayed); Same(first.Draft, replay.Draft);
            var secondWrite = WebsiteDraftWrite.Create(actor, Guid.NewGuid(), "Replace", 1, "更新证书选择", "sites", routing, new(certId, 2, [https]));
            var second = await Save(secondWrite);
            Assert.Equal(2, second.Draft.Tls!.CertificateVersion);
            Assert.NotEqual(first.Draft.Tls.PublicSha256, second.Draft.Tls.PublicSha256);
            held = new(TaskCreationOptions.RunContinuationsAsynchronously); release = new(TaskCreationOptions.RunContinuationsAsynchronously); calls = 0;
            var thirdWrite = WebsiteDraftWrite.Create(actor, Guid.NewGuid(), "Replace", 2, "并发删除前草稿", "sites", routing, new(certId, 2, [https]));
            var saving = Save(thirdWrite, async cancellation =>
            { if (++calls == 2) { held.TrySetResult(); await release.Task.WaitAsync(TimeSpan.FromSeconds(10), cancellation); } });
            await held.Task.WaitAsync(TimeSpan.FromSeconds(10));
            var deleteName = "wd_tls_delete_" + Guid.NewGuid().ToString("N");
            var deleting = DeleteCertificate(certId, 2, deleteName);
            try { await RequireBlocked(deleteName); Assert.False(deleting.IsCompleted); }
            finally { release.TrySetResult(); }
            var third = await saving; await deleting;
            Same(third.Draft, (await Save(thirdWrite)).Draft);
            await Assert.ThrowsAsync<InvalidOperationException>(() => Save(WebsiteDraftWrite.Create(actor, Guid.NewGuid(), "Replace", 3,
                "已删除证书", "sites", routing, new(certId, 2, [https]))));
            var deleted = await Save(WebsiteDraftWrite.Create(actor, Guid.NewGuid(), "DeleteDraft", 3, third.Draft.DisplayName, "sites", routing,
                WebsiteDraftTls.Change(third.Draft.Tls)));
            Assert.Equal("DeletedDraft", deleted.Draft.State); Assert.Equal(2, deleted.Draft.Tls!.CertificateVersion);
            await using (var db = new PlatformDbContext(options))
            {
                var error = await Assert.ThrowsAsync<PostgresException>(() => db.GetService<IMigrator>().MigrateAsync(previous));
                Assert.Contains("website_draft_tls_downgrade_requires_empty_history", error.MessageText, StringComparison.Ordinal);
                Assert.False(db.Database.HasPendingModelChanges());
                Assert.Equal(1, (await db.WebsiteDraftRevisions.AsNoTracking().SingleAsync(row => row.Id == first.RevisionId)).SiteVersion);
                Assert.Contains(await db.Database.GetAppliedMigrationsAsync(), name => name.EndsWith("_WebsiteDraftTlsSelection", StringComparison.Ordinal));
                Assert.Equal(oldJson, (await db.WebsiteDraftRevisions.AsNoTracking().SingleAsync(row => row.SiteId == oldId)).SnapshotJson);
                Assert.Null((await db.WebsiteCertificates.AsNoTracking().SingleAsync(row => row.Id == certId)).ProtectedKey);
            }

            async Task<WebsiteDraftWriteResult> Save(WebsiteDraftWrite command, Func<CancellationToken, Task>? authorize = null,
                TimeProvider? clock = null, string? applicationName = null)
            {
                var selected = applicationName is null ? options : new DbContextOptionsBuilder<PlatformDbContext>().UseNpgsql(
                    new NpgsqlConnectionStringBuilder(connection.ConnectionString) { ApplicationName = applicationName }.ConnectionString).Options;
                await using var db = new PlatformDbContext(selected);
                return await new WebsiteDraftRepository(db, clock ?? TimeProvider.System, protector)
                    .WriteAsync(command, [], authorize ?? (_ => Task.CompletedTask), default);
            }
            async Task<WebsiteCertificateResult> SaveCertificate(string owner, Guid id, long version, string[] names,
                Func<CancellationToken, Task>? authorize = null)
            {
                using var material = WebsiteCertificateMaterial.CreateSelfSigned(names, WebsiteCertificateKeyAlgorithm.EcdsaP256, 1, TimeProvider.System);
                var pem = material.ExportCertificateChainPem(); var information = JsonSerializer.Serialize(material.Information);
                var publicSha = WebsiteDraftWrite.Hash(pem + "\n" + information); var bytes = material.ExportPkcs8PrivateKey(); byte[] encrypted;
                try { encrypted = protector.Protect(new(owner, id, version + 1, publicSha), bytes); }
                finally { CryptographicOperations.ZeroMemory(bytes); }
                await using var db = new PlatformDbContext(options);
                return await new WebsiteCertificateRepository(db, protector, TimeProvider.System).WriteAsync(new(owner, actor.LoginBinding!, "tls-native",
                    Guid.NewGuid(), id, version, "Save", new string('c', 64), "测试证书", "SelfSigned", pem, information, publicSha, encrypted),
                    authorize ?? (_ => Task.CompletedTask), default);
            }
            async Task DeleteCertificate(Guid id, long version, string applicationName)
            {
                var selected = new DbContextOptionsBuilder<PlatformDbContext>().UseNpgsql(new NpgsqlConnectionStringBuilder(connection.ConnectionString)
                    { ApplicationName = applicationName }.ConnectionString).Options;
                await using var db = new PlatformDbContext(selected);
                await new WebsiteCertificateRepository(db, protector, TimeProvider.System).WriteAsync(new(actor.Subject, actor.LoginBinding!, "tls-native",
                    Guid.NewGuid(), id, version, "Delete", new string('d', 64), "", "", "", "", "", null), _ => Task.CompletedTask, default);
            }
            async Task RequireBlocked(string applicationName)
            {
                var deadline = DateTimeOffset.UtcNow.AddSeconds(5);
                while (true)
                {
                    await using var db = new PlatformDbContext(options);
                    var blocked = await db.Database.SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM pg_stat_activity WHERE datname=current_database() AND application_name={applicationName} AND cardinality(pg_blocking_pids(pid))>0").SingleAsync();
                    if (blocked == 1) return;
                    Assert.True(DateTimeOffset.UtcNow < deadline, "The actual PostgreSQL waiter was not observed.");
                    await Task.Delay(25);
                }
            }
        }
        finally { keyDirectory.Delete(recursive: true); }
    }

    private static void Same(WebsiteDraftSnapshot expected, WebsiteDraftSnapshot actual) =>
        Assert.Equal(WebsiteDraftWrite.SerializeSnapshot(expected), WebsiteDraftWrite.SerializeSnapshot(actual));
    private sealed class TestClock(DateTimeOffset now) : TimeProvider
    { public DateTimeOffset Now { get; set; } = now; public override DateTimeOffset GetUtcNow() => Now; }
}
