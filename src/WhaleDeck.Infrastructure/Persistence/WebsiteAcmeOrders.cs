using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using WhaleDeck.Application.Models;
using WhaleDeck.Application.Sites;
using WhaleDeck.Domain.Entities;

namespace WhaleDeck.Infrastructure.Persistence;

public sealed partial class WebsiteAcmeOrders(PlatformDbContext db, IDataProtectionProvider protection,
    IWebsiteAcmeClient client, TimeProvider clock, IWebsiteCertificateKeyProtector certificates) : IWebsiteAcmeOrders, IWebsiteAcmeRenewalStore
{
    private string Authority => client.DirectoryUrl.AbsoluteUri;
    private const string Purpose = "WhaleDeck.WebsiteAcme.v1";

    public async Task<WebsiteAcmeStatus> ReadAsync(TerminalActor actor, Guid id,
        Func<CancellationToken, Task> authorize, CancellationToken token)
    {
        await authorize(token);
        var row = await Find(actor.Subject, id, token) ?? throw new KeyNotFoundException("WEBSITE_ACME_NOT_FOUND");
        var result = Status(row);
        await authorize(token);
        return result;
    }

    public async Task<WebsiteAcmeStatus> SubmitAsync(TerminalActor actor, WebsiteAcmeRequest request,
        Func<CancellationToken, Task> authorize, CancellationToken token)
    {
        await authorize(token);
        var owner = actor.Subject;
        var spec = request.Normalize();
        var digest = Digest(spec);
        var prior = await Find(owner, spec.Id, token);
        if (prior is not null)
        {
            Match(prior, digest);
            await authorize(token);
            return Status(prior);
        }
        var accountKey = await Locked(owner, async ct =>
        {
            if (await OpenOrder(owner, spec, ct)) throw Conflict();
            var stored = await Account(owner, ct);
            if (stored is not null) return stored;
            var key = Generate(AccountProtector(owner));
            db.Add(new WebsiteAcmeAccountRecord { OwnerSubject = owner, Authority = Authority,
                ProtectedKey = key, CreatedAtUtc = clock.GetUtcNow() });
            Audit(actor, spec.Id, "account");
            return key;
        }, authorize, token);
        using var account = OpenKey(AccountProtector(owner), accountKey);

        // Only this callback may open the submission gate. Never send a CA request inside an EF retry.
        async Task Reserve(CancellationToken ct)
        {
            await Locked(owner, async locked =>
            {
                if (await Find(owner, spec.Id, locked) is not null || await OpenOrder(owner, spec, locked))
                    throw Conflict();
                var history = db.Set<WebsiteAcmeOrderRecord>().Where(row => row.OwnerSubject == owner);
                if (await history.CountAsync(locked) >= 2048) throw new InvalidOperationException("WEBSITE_ACME_BUDGET");
                var now = clock.GetUtcNow();
                var scope = Scope(owner, spec.Id, spec.CertificateId, digest);
                db.Add(new WebsiteAcmeOrderRecord
                {
                    Id = spec.Id, OwnerSubject = owner, Authority = Authority, CertificateId = spec.CertificateId,
                    RequestSha256 = digest, ProtectedRequest = scope.CreateProtector("request").Protect(JsonSerializer.SerializeToUtf8Bytes(spec)),
                    ProtectedKey = Generate(scope.CreateProtector("leaf")), CreatedAtUtc = now, UpdatedAtUtc = now
                });
                Audit(actor, spec.Id, "submitting");
                return true;
            }, authorize, ct);
        }

        // Capture the CA's address before buffering the response. Do not hold a transaction across HTTP.
        Task SaveReceipt(WebsiteAcmeOrder receipt, CancellationToken ct) =>
            Locked(owner, async locked =>
            {
                var row = await Current(owner, spec.Id, digest, locked);
                if (row.State == "ReceiptPending" && ReadOrder(row) == receipt) return true;
                if (row.State != "Submitting") throw Conflict();
                row.ProtectedOrder = Scope(row).CreateProtector("order").Protect(JsonSerializer.SerializeToUtf8Bytes(receipt));
                row.State = "ReceiptPending";
                row.UpdatedAtUtc = clock.GetUtcNow();
                Audit(actor, spec.Id, "receipt");
                return true;
            }, authorize, ct);

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromMinutes(3));
        var order = await client.OrderAsync(account, spec.Domains, spec.AcceptedTerms, authorize, deadline.Token,
            Reserve, SaveReceipt);
        return await AcceptReceiptAsync(actor, spec, order, authorize, deadline.Token);
    }

    public async Task<WebsiteCertificateMaterial> CompleteAsync(TerminalActor actor, WebsiteAcmeRequest request,
        IWebsiteAcmeChallenges challenges, Func<CancellationToken, Task> authorize, CancellationToken token,
        Guid? verificationLease = null)
    {
        await authorize(token);
        var owner = actor.Subject;
        var spec = request.Normalize();
        var digest = Digest(spec);
        var lease = verificationLease ?? Guid.NewGuid();
        var row = await Locked(owner, async ct =>
        {
            var current = await Current(owner, spec.Id, digest, ct);
            if (current.State == "Issued") return current;
            if (current.State == "Stored") throw new InvalidOperationException("WEBSITE_ACME_ALREADY_STORED");
            if (current.State != "Ordered") throw new InvalidOperationException("WEBSITE_ACME_SUBMISSION_UNKNOWN");
            var now = clock.GetUtcNow();
            if (verificationLease.HasValue)
            {
                if (current.ProtectedVerification is null || current.Lease != lease || current.LeaseUntilUtc <= now)
                    throw Conflict();
                return current;
            }
            if (current.ProtectedVerification is not null || (current.LeaseUntilUtc > now && current.Lease != lease))
                throw Conflict();
            current.VerificationFailed = false;
            current.Lease = lease;
            current.LeaseUntilUtc = now.AddMinutes(12);
            current.UpdatedAtUtc = now;
            return current;
        }, authorize, token);

        WebsiteCertificateMaterial? issued = null;
        try
        {
            var scope = Scope(row);
            using var leaf = OpenKey(scope.CreateProtector("leaf"), row.ProtectedKey ?? throw Invalid());
            if (row.State == "Issued")
            {
                issued = ReadIssued(row, scope, leaf);
            }
            else
            {
                using var account = OpenKey(AccountProtector(owner), await Account(owner, token) ?? throw Invalid());
                var order = ReadOrder(row);
                async Task Recheck(CancellationToken ct)
                {
                    await authorize(ct);
                    var now = clock.GetUtcNow();
                    if (now >= row.LeaseUntilUtc || !await db.Set<WebsiteAcmeOrderRecord>().AnyAsync(r =>
                        r.OwnerSubject == owner && r.Id == spec.Id && r.Lease == lease && r.LeaseUntilUtc > now &&
                        r.State == "Ordered" && r.RequestSha256 == digest, ct)) throw Conflict();
                }
                issued = await client.CompleteAsync(order, account, leaf, spec.Domains, challenges, Recheck, token);
                var chain = scope.CreateProtector("chain").Protect(Encoding.ASCII.GetBytes(issued.ExportCertificateChainPem()));
                await Locked(owner, async ct =>
                {
                    var current = await Current(owner, spec.Id, digest, ct);
                    if (current.Lease != lease || current.LeaseUntilUtc <= clock.GetUtcNow()) throw Conflict();
                    current.ProtectedChain = chain;
                    current.ProtectedVerification = null;
                    current.State = "Issued";
                    current.Lease = null;
                    current.LeaseUntilUtc = null;
                    current.UpdatedAtUtc = clock.GetUtcNow();
                    Audit(actor, spec.Id, "issued");
                    return true;
                }, authorize, token);
            }
            await authorize(token);
            token.ThrowIfCancellationRequested();
            return issued;
        }
        catch
        {
            issued?.Dispose();
            if (!verificationLease.HasValue && row.State == "Ordered") await Release(owner, spec.Id, lease);
            throw;
        }
    }

    private async Task Release(string owner, Guid id, Guid lease)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try
        {
            await db.Set<WebsiteAcmeOrderRecord>().Where(r => r.OwnerSubject == owner && r.Id == id && r.Lease == lease)
                .ExecuteUpdateAsync(s => s.SetProperty(r => r.Lease, (Guid?)null)
                    .SetProperty(r => r.LeaseUntilUtc, (DateTimeOffset?)null), timeout.Token);
        }
        catch (Exception error) when (error is OperationCanceledException or System.Data.Common.DbException or TimeoutException)
        { /* The claim expires even when the database is unavailable. */ }
    }

    private async Task<bool> OpenOrder(string owner, WebsiteAcmeRequest spec, CancellationToken token)
    {
        // A page reload can generate a new certificate ID after an unknown submit result.
        // Check the intended site and names while holding the same owner lock as reservation.
        var pending = db.Set<WebsiteAcmeOrderRecord>().AsNoTracking().Where(row => row.OwnerSubject == owner &&
            row.Authority == Authority && row.State != "Issued" && row.State != "Stored" && row.State != "Closed")
            .Select(row => new { row.Id, row.CertificateId, row.RequestSha256, row.ProtectedRequest });
        await foreach (var row in pending.AsAsyncEnumerable().WithCancellation(token))
        {
            if (row.CertificateId == spec.CertificateId) return true;
            var prior = ReadRequest(owner, row.Id, row.CertificateId, row.RequestSha256, row.ProtectedRequest);
            if (prior.SiteId == spec.SiteId && prior.Domains.SequenceEqual(spec.Domains)) return true;
        }
        return false;
    }

    private Task<byte[]?> Account(string owner, CancellationToken token) =>
        db.Set<WebsiteAcmeAccountRecord>().AsNoTracking().Where(r => r.OwnerSubject == owner && r.Authority == Authority)
            .Select(r => r.ProtectedKey).SingleOrDefaultAsync(token);

    private Task<WebsiteAcmeOrderRecord?> Find(string owner, Guid id, CancellationToken token) =>
        db.Set<WebsiteAcmeOrderRecord>().AsNoTracking().SingleOrDefaultAsync(row => row.Id == id && row.OwnerSubject == owner, token);

    private async Task<WebsiteAcmeOrderRecord> Current(string owner, Guid id, string digest, CancellationToken token)
    {
        var row = await Find(owner, id, token) ?? throw new KeyNotFoundException("WEBSITE_ACME_NOT_FOUND");
        Match(row, digest);
        db.Attach(row);
        return row;
    }

    private void Match(WebsiteAcmeOrderRecord row, string digest)
    {
        if (row.RequestSha256 != digest || row.Authority != Authority) throw Conflict();
        _ = Status(row);
    }

    private WebsiteAcmeStatus Status(WebsiteAcmeOrderRecord row)
    {
        if (row.Authority != Authority) throw Conflict();
        var spec = ReadRequest(row.OwnerSubject, row.Id, row.CertificateId, row.RequestSha256, row.ProtectedRequest);
        return new(spec, DisplayState(row.State, row.ProtectedVerification is not null, row.VerificationFailed,
            row.LeaseUntilUtc, clock.GetUtcNow()), row.UpdatedAtUtc);
    }

    private WebsiteAcmeRequest ReadRequest(string owner, Guid id, Guid certificateId, string digest, byte[] encrypted)
    {
        var scope = Scope(owner, id, certificateId, digest);
        var spec = JsonSerializer.Deserialize<WebsiteAcmeRequest>(Unseal(scope, "request", encrypted)) ?? throw Invalid();
        if (spec.Id != id || spec.CertificateId != certificateId || Digest(spec) != digest) throw Invalid();
        return spec;
    }

    private void Audit(TerminalActor actor, Guid id, string action, string result = "Succeeded") => db.AuditEvents.Add(new AuditEvent
    {
        ActorSubject = actor.Subject, TraceId = actor.TraceId, Action = "websites.acme." + action, Result = result,
        TargetType = "website-acme", TargetId = id.ToString("D"), OccurredAtUtc = clock.GetUtcNow()
    });

    private Task<T> Locked<T>(string owner, Func<CancellationToken, Task<T>> work,
        Func<CancellationToken, Task> authorize, CancellationToken token) =>
        db.Database.CreateExecutionStrategy().ExecuteAsync(async ct =>
        {
            if (db.ChangeTracker.HasChanges() || db.Database.CurrentTransaction is not null ||
                System.Transactions.Transaction.Current is not null) throw Conflict();
            var tracked = db.ChangeTracker.Entries().Select(e => e.Entity).ToHashSet(ReferenceEqualityComparer.Instance);
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            try
            {
                await db.Database.ExecuteSqlRawAsync("SET LOCAL lock_timeout='5s'", ct);
                var key = "whaledeck:website-acme:" + owner;
                await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key},0))", ct);
                await authorize(ct);
                var result = await work(ct);
                await db.SaveChangesAsync(ct);
                await authorize(ct);
                await tx.CommitAsync(ct);
                return result;
            }
            finally
            {
                foreach (var entry in db.ChangeTracker.Entries().Where(e => !tracked.Contains(e.Entity) &&
                    e.Entity is WebsiteAcmeAccountRecord or WebsiteAcmeOrderRecord or WebsiteCertificateRecord or WebsiteCertificateChange or WebsiteAcmeRenewalRecord or NotificationEvent or AuditEvent).ToArray())
                    entry.State = EntityState.Detached;
            }
        }, token);

    private IDataProtector AccountProtector(string owner) => protection.CreateProtector(Purpose, owner, Authority, "account");
    private IDataProtector Scope(WebsiteAcmeOrderRecord row) => Scope(row.OwnerSubject, row.Id, row.CertificateId, row.RequestSha256);
    private IDataProtector Scope(string owner, Guid id, Guid certificateId, string digest) =>
        protection.CreateProtector(Purpose, owner, Authority, "operation", id.ToString("D"), certificateId.ToString("D"), digest);
    private static string Digest(WebsiteAcmeRequest spec) => WebsiteCertificateManagement.Digest(JsonSerializer.Serialize(spec));
    private static InvalidOperationException Conflict() => new("WEBSITE_ACME_CHANGED");
    private static InvalidOperationException Invalid() => new("WEBSITE_ACME_STORAGE_UNAVAILABLE");

    private static byte[] Generate(IDataProtector protector)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var bytes = key.ExportPkcs8PrivateKey();
        try { return protector.Protect(bytes); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    private static byte[] Unseal(IDataProtector scope, string purpose, byte[] ciphertext)
    {
        try { return scope.CreateProtector(purpose).Unprotect(ciphertext); }
        catch (CryptographicException) { throw Invalid(); }
    }

    private static ECDsa OpenKey(IDataProtector protector, byte[] ciphertext)
    {
        byte[]? data = null;
        var key = ECDsa.Create();
        try
        {
            data = protector.Unprotect(ciphertext);
            key.ImportPkcs8PrivateKey(data, out var read);
            if (read != data.Length) throw Invalid();
            return key;
        }
        catch (Exception error) when (error is CryptographicException or InvalidOperationException)
        { key.Dispose(); throw Invalid(); }
        finally { if (data is not null) CryptographicOperations.ZeroMemory(data); }
    }
}
