using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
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
using WhaleDeck.Domain.Entities;
using WhaleDeck.Infrastructure.Agent;
using WhaleDeck.Infrastructure.Identity;
using WhaleDeck.Infrastructure.Persistence;

namespace WhaleDeck.IntegrationTests;

public sealed class WebsiteCertificatePostgresFactAttribute : FactAttribute
{
    public WebsiteCertificatePostgresFactAttribute()
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WHALEDECK_NATIVE_CERTIFICATE_CONNECTION")))
            Skip = "Requires a dedicated non-superuser PostgreSQL database for certificate storage and migration tests.";
    }
}

public sealed class NativeWebsiteCertificateTests
{
    [WebsiteCertificatePostgresFact]
    public async Task EncryptedCertificatesSurviveReopenAndSerializeReplayReplacementRevocationAndDeletion()
    {
        var connection = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("WHALEDECK_NATIVE_CERTIFICATE_CONNECTION"));
        if (connection.Database is null || !Regex.IsMatch(connection.Database, "^wdv_cert_[a-f0-9]{16}$") || connection.Username == "postgres")
            throw new InvalidOperationException("Certificate tests require their own application-owned database.");
        var options = new DbContextOptionsBuilder<PlatformDbContext>().UseNpgsql(connection.ConnectionString).Options;
        await using (var conn = new NpgsqlConnection(connection.ConnectionString))
        {
            await conn.OpenAsync();
            await using var command = new NpgsqlCommand("""
                SELECT NOT (r.rolsuper OR r.rolcreatedb OR r.rolcreaterole OR r.rolreplication), pg_get_userbyid(d.datdba)=current_user
                FROM pg_roles r CROSS JOIN pg_database d WHERE r.rolname=current_user AND d.datname=current_database()
                """, conn);
            await using var reader = await command.ExecuteReaderAsync(); Assert.True(await reader.ReadAsync());
            Assert.True(reader.GetBoolean(0)); Assert.True(reader.GetBoolean(1));
        }
        await using (var db = new PlatformDbContext(options))
        {
            await db.GetService<IMigrator>().MigrateAsync(PreviousCertificateMigration(db));
            db.PlatformSettings.Add(new() { Key = "certificate-upgrade-marker", ValueJson = "{\"kept\":true}", Version = 7, UpdatedBySubject = "certificate-qa" });
            await db.SaveChangesAsync();
            await db.Database.MigrateAsync(); Assert.False(db.Database.HasPendingModelChanges());
            Assert.Equal(7, (await db.PlatformSettings.SingleAsync(row => row.Key == "certificate-upgrade-marker")).Version);
        }
        var keys = new DirectoryInfo(Path.Combine(Path.GetTempPath(), "wd-certificate-keys-" + Guid.NewGuid().ToString("N")));
        keys.Create(); if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(keys.FullName, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        try
        {
            var protector = new WebsiteCertificateKeyProtector(DataProtectionProvider.Create(keys));
            var sessions = new MemoryBffSessionStorage(TimeProvider.System); var directory = new CurrentDirectory();
            var actor = new TerminalActor("certificate-owner", null, [], BffSessionValidation.Binding(new string('c', 64)), "certificate-native", null);
            Assert.True(await sessions.CreateAsync(actor.LoginBinding, actor.Subject, new byte[] { 1 }, DateTimeOffset.UtcNow.AddHours(1), default));
            var authorization = new WebsiteAuthorization(directory, sessions, TimeProvider.System);
            var id = Guid.NewGuid(); var firstKey = Guid.NewGuid();
            var first = await WithService(service => service.SelfSignedAsync(actor, firstKey, id, 0, "测试证书", ["certificate.test", "127.0.0.1"], WebsiteCertificateKeyAlgorithm.EcdsaP256, 30, default));
            Assert.False(first.Replayed); Assert.False(first.Certificate.Information.TrustValidated);
            var firstCipher = await Cipher();
            Assert.Equal("stored", (await WithService(service => service.GetAsync(actor, id, default))).KeyState);
            var replay = await WithService(service => service.SelfSignedAsync(actor, firstKey, id, 0, "测试证书", ["certificate.test", "127.0.0.1"], WebsiteCertificateKeyAlgorithm.EcdsaP256, 30, default));
            Assert.True(replay.Replayed); Same(first.Certificate, replay.Certificate); Assert.Equal(firstCipher, await Cipher());
            await Assert.ThrowsAsync<InvalidOperationException>(() => WithService(service => service.SelfSignedAsync(actor, firstKey, id, 0, "changed", ["certificate.test"], WebsiteCertificateKeyAlgorithm.EcdsaP256, 30, default)));
            await using (var db = new PlatformDbContext(options))
            {
                var repo = new WebsiteCertificateRepository(db, protector, TimeProvider.System);
                Assert.Null(await repo.FindAsync("peer", id, default)); Assert.Empty((await repo.ListAsync("peer", null, 30, default)).Items);
                Same(first.Certificate, (await repo.FindChangeAsync(actor.Subject, actor.LoginBinding!, firstKey, default))!.Certificate);
                Assert.Null(await repo.FindChangeAsync("peer", actor.LoginBinding!, firstKey, default));
                Assert.Null(await repo.FindChangeAsync(actor.Subject, new string('d', 64), firstKey, default));
                var requestSha = (await db.WebsiteCertificateChanges.AsNoTracking().SingleAsync()).RequestSha256;
                await Assert.ThrowsAsync<InvalidOperationException>(() => repo.ReplayAsync(actor.Subject, new string('d', 64), firstKey, requestSha, default));
                Assert.Single((await repo.ListAsync(actor.Subject, null, 30, default)).Items);
                Assert.Empty((await repo.ListAsync(actor.Subject, id, 30, default)).Items);
                Assert.Null((await repo.ListAsync(actor.Subject, null, 30, default)).NextAfter);
            }
            using var replacement = WebsiteCertificateMaterial.CreateSelfSigned(["replacement.test"], WebsiteCertificateKeyAlgorithm.EcdsaP384, 60, TimeProvider.System);
            var keyBytes = replacement.ExportPkcs8PrivateKey();
            string pem;
            try { pem = PemEncoding.WriteString("PRIVATE KEY", keyBytes); }
            finally { CryptographicOperations.ZeroMemory(keyBytes); }
            var second = await WithService(service => service.ImportAsync(actor, Guid.NewGuid(), id, 1, "替换证书", replacement.ExportCertificateChainPem(), pem, default));
            Assert.Equal(2, second.Certificate.Version); Assert.Equal(replacement.Information.Sha256, second.Certificate.Information.Sha256);
            Assert.NotEqual(firstCipher, await Cipher());
            await using (var db = new PlatformDbContext(options))
            {
                var reopened = new WebsiteCertificateRepository(db, new WebsiteCertificateKeyProtector(DataProtectionProvider.Create(keys)), TimeProvider.System);
                Same(second.Certificate, (await reopened.FindAsync(actor.Subject, id, default))!.Certificate);
                Assert.Equal("stored", (await reopened.FindAsync(actor.Subject, id, default))!.KeyState);
                var unavailable = new WebsiteCertificateRepository(db, new WebsiteCertificateKeyProtector(new EphemeralDataProtectionProvider()), TimeProvider.System);
                Assert.Equal("unavailable", (await unavailable.FindAsync(actor.Subject, id, default))!.KeyState);
            }
            async Task<bool> Race(string name)
            {
                try { await WithService(service => service.SelfSignedAsync(actor, Guid.NewGuid(), id, 2, name, ["race.test"], WebsiteCertificateKeyAlgorithm.EcdsaP256, 30, default)); return true; }
                catch (InvalidOperationException error) when (error.Message == "WEBSITE_CERTIFICATE_CHANGED") { return false; }
            }
            var race = await Task.WhenAll(Race("并发一"), Race("并发二")); Assert.Single(race, success => success);
            var before = await WithService(service => service.GetAsync(actor, id, default)); var beforeCipher = await Cipher();
            Assert.Equal(3, before.Certificate.Version);
            directory.DenyAtCall = directory.Calls + 4;
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => WithService(service => service.SelfSignedAsync(actor, Guid.NewGuid(), id, 3, "不应保存", ["revoked.test"], WebsiteCertificateKeyAlgorithm.EcdsaP256, 30, default)));
            directory.DenyAtCall = int.MaxValue;
            Same(before.Certificate, (await WithService(service => service.GetAsync(actor, id, default))).Certificate);
            Assert.Equal(beforeCipher, await Cipher());
            await using (var db = new PlatformDbContext(options))
            {
                Assert.Equal(3, await db.WebsiteCertificateChanges.CountAsync());
                Assert.Equal(3, await db.AuditEvents.CountAsync(row => row.TargetType == "website-certificate"));
                var row = await db.WebsiteCertificates.SingleAsync(); row.ProtectedKey = [1, 2, 3]; await db.SaveChangesAsync();
            }
            Assert.Equal("unavailable", (await WithService(service => service.GetAsync(actor, id, default))).KeyState);
            await using (var db = new PlatformDbContext(options))
            {
                var row = await db.WebsiteCertificates.SingleAsync(); row.ProtectedKey = beforeCipher;
                var seed = await db.WebsiteCertificateChanges.AsNoTracking().FirstAsync();
                db.WebsiteCertificateChanges.AddRange(Enumerable.Range(0, 2045).Select(_ => new WebsiteCertificateChange {
                    Id = Guid.NewGuid(), CertificateId = id, OwnerSubject = actor.Subject, IdempotencyKey = Guid.NewGuid(),
                    LoginBinding = actor.LoginBinding!, RequestSha256 = seed.RequestSha256, SnapshotJson = seed.SnapshotJson,
                    CreatedAtUtc = seed.CreatedAtUtc }));
                await db.SaveChangesAsync();
            }
            await using (var db = new PlatformDbContext(options))
            {
                var applied = (await db.Database.GetAppliedMigrationsAsync()).ToArray();
                var error = await Assert.ThrowsAsync<PostgresException>(() => db.GetService<IMigrator>().MigrateAsync(PreviousCertificateMigration(db)));
                Assert.Equal("P0001", error.SqlState);
                Assert.Contains("website_certificate_downgrade_requires_empty_history", error.MessageText, StringComparison.Ordinal);
                var certificateIndex = Array.FindIndex(applied, name => name.EndsWith("_WebsiteCertificateStorage", StringComparison.Ordinal));
                Assert.True(certificateIndex > 0);
                Assert.Equal(applied.Take(certificateIndex + 1), await db.Database.GetAppliedMigrationsAsync());
                await db.Database.MigrateAsync();
                Assert.Equal(applied, (await db.Database.GetAppliedMigrationsAsync()).ToArray());
            }
            Assert.Equal(beforeCipher, await Cipher());
            await Assert.ThrowsAsync<InvalidOperationException>(() => WithService(service => service.SelfSignedAsync(actor, Guid.NewGuid(), id, 3,
                "已满不可保存", ["full.test"], WebsiteCertificateKeyAlgorithm.EcdsaP256, 30, default)));
            Assert.Equal(beforeCipher, await Cipher());
            var deleteKey = Guid.NewGuid();
            await Assert.ThrowsAsync<ArgumentException>(() => WithService(service => service.DeleteAsync(actor, deleteKey, id, 3, false, default)));
            var deleted = await WithService(service => service.DeleteAsync(actor, deleteKey, id, 3, true, default));
            Assert.Equal("Deleted", deleted.Certificate.State); Assert.Equal(4, deleted.Certificate.Version);
            Assert.True((await WithService(service => service.DeleteAsync(actor, deleteKey, id, 3, true, default))).Replayed);
            await Assert.ThrowsAsync<KeyNotFoundException>(() => WithService(service => service.GetAsync(actor, id, default)));
            Assert.Empty((await WithService(service => service.ListAsync(actor, null, 30, default))).Items);
            var original = await WithService(service => service.SelfSignedAsync(actor, firstKey, id, 0, "测试证书", ["certificate.test", "127.0.0.1"], WebsiteCertificateKeyAlgorithm.EcdsaP256, 30, default));
            Assert.True(original.Replayed); Same(first.Certificate, original.Certificate);
            await using (var db = new PlatformDbContext(options))
            {
                Assert.Null((await db.WebsiteCertificates.SingleAsync()).ProtectedKey);
                Assert.Equal(2049, await db.WebsiteCertificateChanges.CountAsync());
                var history = string.Join('\n', await db.WebsiteCertificateChanges.Select(row => row.SnapshotJson).ToArrayAsync());
                var audit = string.Join('\n', await db.AuditEvents.Where(row => row.TargetType == "website-certificate").Select(row => row.DetailJson).ToArrayAsync());
                Assert.DoesNotContain("PRIVATE KEY", history + audit); Assert.DoesNotContain(pem, history + audit);
                Assert.Equal(4, await db.AuditEvents.CountAsync(row => row.TargetType == "website-certificate"));
            }

            await Api.WebsiteHttpTests.VerifyNativeCertificateHttpAsync(options);

            async Task<T> WithService<T>(Func<WebsiteCertificateManagement, Task<T>> action)
            {
                await using var db = new PlatformDbContext(options);
                return await action(new(authorization, new WebsiteCertificateRepository(db, protector, TimeProvider.System), protector, TimeProvider.System));
            }
            async Task<byte[]> Cipher()
            { await using var db = new PlatformDbContext(options); return (await db.WebsiteCertificates.AsNoTracking().SingleAsync()).ProtectedKey!; }
        }
        finally { keys.Delete(recursive: true); }
    }

    private static string PreviousCertificateMigration(PlatformDbContext db)
    {
        var migrations = db.Database.GetMigrations().ToArray();
        var certificate = Assert.Single(migrations, name => name.EndsWith("_WebsiteCertificateStorage", StringComparison.Ordinal));
        var index = Array.IndexOf(migrations, certificate); Assert.True(index > 0);
        return migrations[index - 1];
    }

    private static void Same(WebsiteCertificateSnapshot expected, WebsiteCertificateSnapshot actual) =>
        Assert.Equal(JsonSerializer.Serialize(expected), JsonSerializer.Serialize(actual));

    private sealed class CurrentDirectory : IPrivilegedIdentityDirectory
    {
        private int calls;
        public int Calls => Volatile.Read(ref calls);
        public int DenyAtCall { get; set; } = int.MaxValue;
        public Task<CurrentUserDto> ResolveForPrivilegedActionAsync(string subject, string? name, CancellationToken cancellationToken) =>
            Task.FromResult(new CurrentUserDto(subject, name, [], Interlocked.Increment(ref calls) < DenyAtCall, DateTimeOffset.UtcNow.AddHours(1)));
    }
}
