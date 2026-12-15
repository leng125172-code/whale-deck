using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using WhaleDeck.Application.Models;
using WhaleDeck.Application.Sites;
using WhaleDeck.Domain.Entities;

namespace WhaleDeck.Infrastructure.Persistence;

public sealed class WebsiteCertificateRevocationStore(PlatformDbContext db, TimeProvider clock) : IWebsiteCertificateRevocationStore
{
    public Task RecordAsync(TerminalActor actor, WebsiteCertificatePublicMaterial material,
        Func<CancellationToken, Task> authorize, CancellationToken token) =>
        db.Database.CreateExecutionStrategy().ExecuteAsync(ct => RecordOnce(actor, material, authorize, ct), token);

    private async Task RecordOnce(TerminalActor actor, WebsiteCertificatePublicMaterial material,
        Func<CancellationToken, Task> authorize, CancellationToken token)
    {
        if (db.ChangeTracker.HasChanges() || actor.Subject != material.Owner)
            throw new InvalidOperationException("WEBSITE_CERTIFICATE_CHANGED");
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        await db.Database.ExecuteSqlRawAsync("SET LOCAL lock_timeout = '5s'", token);
        var ownerLock = "whaledeck:website-certificates:" + actor.Subject;
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({ownerLock},0))", token);
        await authorize(token);
        var current = await db.WebsiteCertificates.AsNoTracking().Where(row => row.Id == material.Id &&
            row.OwnerSubject == actor.Subject && row.State == "Active")
            .Select(row => new WebsiteCertificatePublicMaterial(row.OwnerSubject, row.Id, row.Version,
                row.CertificateChainPem, row.InformationJson, row.PublicSha256)).SingleOrDefaultAsync(token);
        if (current != material) throw new InvalidOperationException("WEBSITE_CERTIFICATE_CHANGED");
        using var leaf = X509Certificate2.CreateFromPem(material.CertificateChainPem);
        var fingerprint = Fingerprint(leaf);
        if (await Known(db, actor.Subject, fingerprint, token))
        {
            await authorize(token);
            await transaction.CommitAsync(token);
            return;
        }
        var now = clock.GetUtcNow();
        var observation = new WebsiteCertificateRevocation { OwnerSubject = actor.Subject, Fingerprint = fingerprint,
            CertificateId = material.Id, CertificateVersion = material.Version, ObservedAtUtc = now };
        var audit = new AuditEvent { ActorSubject = actor.Subject, TraceId = actor.TraceId,
            Action = "websites.certificates.revoked", TargetType = "website-certificate",
            TargetId = material.Id.ToString("D"), OccurredAtUtc = now,
            DetailJson = JsonSerializer.Serialize(new { material.Version, fingerprint }) };
        try
        {
            db.Add(observation);
            db.Add(audit);
            await db.SaveChangesAsync(token);
            await authorize(token);
            token.ThrowIfCancellationRequested();
            await transaction.CommitAsync(token);
        }
        finally
        {
            db.Entry(observation).State = EntityState.Detached;
            db.Entry(audit).State = EntityState.Detached;
        }
    }

    // Both callers hold the certificate owner's transaction lock.
    internal static async Task RequireAllowedAsync(PlatformDbContext db, string owner, X509Certificate2 leaf, CancellationToken token)
    {
        if (await Known(db, owner, Fingerprint(leaf), token))
            throw new InvalidOperationException("WEBSITE_CERTIFICATE_REVOKED");
    }

    private static Task<bool> Known(PlatformDbContext db, string owner, string fingerprint, CancellationToken token) =>
        db.Set<WebsiteCertificateRevocation>().AsNoTracking().AnyAsync(row => row.OwnerSubject == owner && row.Fingerprint == fingerprint, token);

    private static string Fingerprint(X509Certificate2 leaf) => leaf.GetCertHashString(HashAlgorithmName.SHA256).ToLowerInvariant();
}
