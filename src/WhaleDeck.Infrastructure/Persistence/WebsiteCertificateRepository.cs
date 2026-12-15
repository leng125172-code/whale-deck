using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using WhaleDeck.Application.Sites;
using WhaleDeck.Domain.Entities;

namespace WhaleDeck.Infrastructure.Persistence;

public sealed class WebsiteCertificateRepository(PlatformDbContext db, IWebsiteCertificateKeyProtector protector,
    TimeProvider clock) : IWebsiteCertificateRepository
{
    public async Task<WebsiteCertificatePage> ListAsync(string owner, Guid? after, int take, CancellationToken token)
    {
        if (take is < 1 or > 100) throw new ArgumentException("WEBSITE_CERTIFICATE_INPUT_INVALID");
        var query = db.WebsiteCertificates.AsNoTracking().Where(row => row.OwnerSubject == owner && row.State == "Active");
        if (after is not null) query = query.Where(row => row.Id.CompareTo(after.Value) > 0);
        var rows = await query.OrderBy(row => row.Id).Take(take + 1).ToArrayAsync(token);
        return new(rows.Take(take).Select(Entry).ToArray(), rows.Length > take ? rows[take - 1].Id : null);
    }

    public async Task<WebsiteCertificateEntry?> FindAsync(string owner, Guid id, CancellationToken token)
    {
        var row = await db.WebsiteCertificates.AsNoTracking().SingleOrDefaultAsync(row =>
            row.OwnerSubject == owner && row.Id == id && row.State == "Active", token);
        return row is null ? null : Entry(row);
    }

    public async Task<WebsiteCertificateResult?> ReplayAsync(string owner, string login, Guid key, string requestSha256, CancellationToken token)
    {
        var prior = await db.WebsiteCertificateChanges.AsNoTracking().SingleOrDefaultAsync(row =>
            row.OwnerSubject == owner && row.IdempotencyKey == key, token);
        return prior is null ? null : Replay(prior, login, requestSha256);
    }

    public async Task<WebsiteCertificateResult?> FindChangeAsync(string owner, string login, Guid key, CancellationToken token)
    {
        var row = await db.WebsiteCertificateChanges.AsNoTracking().SingleOrDefaultAsync(row =>
            row.OwnerSubject == owner && row.LoginBinding == login && row.IdempotencyKey == key, token);
        return row is null ? null : Replay(row, login, row.RequestSha256);
    }

    public Task<WebsiteCertificateResult> WriteAsync(WebsiteCertificateWrite command, Func<CancellationToken, Task> authorize, CancellationToken token) =>
        db.Database.CreateExecutionStrategy().ExecuteAsync<WebsiteCertificateResult>(_ => WriteOnce(command, authorize, token), token);

    private async Task<WebsiteCertificateResult> WriteOnce(WebsiteCertificateWrite command, Func<CancellationToken, Task> authorize, CancellationToken token)
    {
        if (db.ChangeTracker.HasChanges() || db.ChangeTracker.Entries<WebsiteCertificateRecord>().Any())
            throw new InvalidOperationException("WEBSITE_CERTIFICATE_CONTEXT_NOT_CLEAN");
        var callerEntries = db.ChangeTracker.Entries().Select(entry => entry.Entity).ToHashSet(ReferenceEqualityComparer.Instance);
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        try
        {
            await db.Database.ExecuteSqlRawAsync("SET LOCAL lock_timeout = '5s'", token);
            var lockName = "whaledeck:website-certificates:" + command.Owner;
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({lockName},0))", token);
            await authorize(token);
            var replay = await ReplayAsync(command.Owner, command.LoginBinding, command.Key, command.RequestSha256, token);
            if (replay is not null)
            {
                await authorize(token); await transaction.CommitAsync(token); return replay;
            }
            var snapshot = await StageAsync(command, false, token);
            await db.SaveChangesAsync(token);
            await authorize(token); token.ThrowIfCancellationRequested();
            await transaction.CommitAsync(token);
            return new(snapshot, false);
        }
        catch (DbUpdateConcurrencyException) { throw Changed(); }
        catch (DbUpdateException error) when (error.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        { throw Changed(); }
        finally
        {
            foreach (var entry in db.ChangeTracker.Entries().Where(entry => !callerEntries.Contains(entry.Entity) &&
                         entry.Entity is WebsiteCertificateRecord or WebsiteCertificateChange or AuditEvent).ToArray()) entry.State = EntityState.Detached;
        }
    }

    // Caller holds the certificate owner lock. The surrounding transaction owns save, reauthorization and commit.
    internal async Task<WebsiteCertificateSnapshot> StageAsync(WebsiteCertificateWrite command, bool issued, CancellationToken token, bool renewing = false)
    {
        if (db.Database.CurrentTransaction is null) throw new InvalidOperationException("WEBSITE_CERTIFICATE_TRANSACTION_REQUIRED");
        var current = await db.WebsiteCertificates.SingleOrDefaultAsync(row => row.Id == command.Id, token);
        if (current is not null && current.OwnerSubject != command.Owner) throw Missing();
        if (current is null && command.ExpectedVersion > 0) throw Missing();
        if ((current?.Version ?? 0) != command.ExpectedVersion || current?.State == "Deleted") throw Changed();
        if (command.Action is not ("Save" or "Delete") || command.ExpectedVersion is < 0 or long.MaxValue)
            throw new ArgumentException("WEBSITE_CERTIFICATE_INPUT_INVALID");
        var now = clock.GetUtcNow();
        now = new(now.UtcTicks - now.UtcTicks % 10, TimeSpan.Zero);
        if (current is not null && now < current.UpdatedAtUtc) now = current.UpdatedAtUtc;
        // A manual replacement or deletion cannot inherit consent for a different certificate.
        if (current is not null && !renewing)
            await db.Set<WebsiteAcmeRenewalRecord>().Where(r => r.CertificateId == command.Id &&
                r.OwnerSubject == command.Owner && r.State != "Disabled").ExecuteUpdateAsync(set => set
                    .SetProperty(r => r.State, "Disabled").SetProperty(r => r.Revision, r => r.Revision + 1)
                    .SetProperty(r => r.DueAtUtc, (DateTimeOffset?)null).SetProperty(r => r.ProtectedGrant, (byte[]?)null)
                    .SetProperty(r => r.Lease, (Guid?)null).SetProperty(r => r.LeaseUntilUtc, (DateTimeOffset?)null), token);
        if (command.Action == "Delete")
        {
            if (current is null) throw Missing();
            current.State = "Deleted"; current.ProtectedKey = null;
            current.Version++; current.UpdatedAtUtc = now;
        }
        else
        {
            if (command.ProtectedKey is null || (issued ? command.Origin != "Acme" : command.Origin is not ("Imported" or "SelfSigned")) ||
                WebsiteCertificateManagement.Digest(command.CertificateChainPem + "\n" + command.InformationJson) != command.PublicSha256 ||
                protector.State(new(command.Owner, command.Id, command.ExpectedVersion + 1, command.PublicSha256), command.ProtectedKey) != "stored")
                throw new InvalidOperationException("WEBSITE_CERTIFICATE_KEY_UNAVAILABLE");
            if (current is null && await db.WebsiteCertificates.CountAsync(row => row.OwnerSubject == command.Owner && row.State == "Active", token) >= 200)
                throw Budget();
            var publicBytes = await db.WebsiteCertificates.Where(row => row.OwnerSubject == command.Owner && row.Id != command.Id)
                .SumAsync(row => (long)row.CertificateChainPem.Length, token);
            if (publicBytes + command.CertificateChainPem.Length > 16 * 1024 * 1024) throw Budget();
            if (current is null)
            {
                current = new() { Id = command.Id, OwnerSubject = command.Owner, DisplayName = command.DisplayName,
                    Origin = command.Origin, Version = 0, CertificateChainPem = command.CertificateChainPem,
                    InformationJson = command.InformationJson, PublicSha256 = command.PublicSha256,
                    CreatedAtUtc = now, UpdatedAtUtc = now };
                db.WebsiteCertificates.Add(current);
            }
            current.DisplayName = command.DisplayName; current.Origin = command.Origin;
            current.CertificateChainPem = command.CertificateChainPem; current.InformationJson = command.InformationJson;
            current.PublicSha256 = command.PublicSha256; current.ProtectedKey = command.ProtectedKey.ToArray();
            current.Version++; current.UpdatedAtUtc = now;
        }
        var snapshot = Snapshot(current);
        var json = JsonSerializer.Serialize(snapshot);
        var history = db.WebsiteCertificateChanges.Where(row => row.OwnerSubject == command.Owner);
        var historyBytes = await db.Database.SqlQuery<long>($"SELECT COALESCE(sum(octet_length(snapshot_json)),0)::bigint AS \"Value\" FROM website_certificate_changes WHERE owner_subject={command.Owner}").SingleAsync(token);
        // Reserve room to remove all 200 active keys after ordinary history is full.
        var historyLimit = command.Action == "Delete" ? 2248 : 2048;
        var historyByteLimit = command.Action == "Delete" ? 48 * 1024 * 1024 : 16 * 1024 * 1024;
        if (await history.CountAsync(token) >= historyLimit || historyBytes + Encoding.UTF8.GetByteCount(json) > historyByteLimit) throw Budget();
        db.WebsiteCertificateChanges.Add(new() { Id = Guid.NewGuid(), CertificateId = command.Id, OwnerSubject = command.Owner,
            IdempotencyKey = command.Key, LoginBinding = command.LoginBinding, RequestSha256 = command.RequestSha256,
            SnapshotJson = json, CreatedAtUtc = now });
        db.AuditEvents.Add(new() { ActorSubject = command.Owner, TraceId = command.TraceId,
            Action = command.Action == "Delete" ? "websites.certificates.delete" : "websites.certificates.save",
            TargetType = "website-certificate", TargetId = command.Id.ToString("D"), OccurredAtUtc = now,
            DetailJson = JsonSerializer.Serialize(new { snapshot.Version, snapshot.Origin, snapshot.State, snapshot.Information.Sha256 }) });
        return snapshot;
    }

    private WebsiteCertificateEntry Entry(WebsiteCertificateRecord row) => new(Snapshot(row),
        row.ProtectedKey is null ? "unavailable" : protector.State(new(row.OwnerSubject, row.Id, row.Version, row.PublicSha256), row.ProtectedKey));

    private static WebsiteCertificateSnapshot Snapshot(WebsiteCertificateRecord row) => new(row.Id, row.DisplayName, row.Origin,
        row.State, row.Version, JsonSerializer.Deserialize<WebsiteCertificateInformation>(row.InformationJson)
            ?? throw new InvalidOperationException("WEBSITE_CERTIFICATE_STORAGE_INVALID"), row.CreatedAtUtc, row.UpdatedAtUtc);

    private static WebsiteCertificateResult Replay(WebsiteCertificateChange row, string login, string request)
    {
        if (row.LoginBinding != login || row.RequestSha256 != request) throw new InvalidOperationException("WEBSITE_CERTIFICATE_IDEMPOTENCY_CONFLICT");
        return new(JsonSerializer.Deserialize<WebsiteCertificateSnapshot>(row.SnapshotJson)
            ?? throw new InvalidOperationException("WEBSITE_CERTIFICATE_STORAGE_INVALID"), true);
    }
    private static InvalidOperationException Changed() => new("WEBSITE_CERTIFICATE_CHANGED");
    private static InvalidOperationException Budget() => new("WEBSITE_CERTIFICATE_BUDGET");
    private static KeyNotFoundException Missing() => new("WEBSITE_CERTIFICATE_NOT_FOUND");
}
