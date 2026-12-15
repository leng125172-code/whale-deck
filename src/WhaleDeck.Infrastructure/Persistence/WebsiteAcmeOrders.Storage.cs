using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using WhaleDeck.Application.Models;
using WhaleDeck.Application.Sites;
using WhaleDeck.Domain.Entities;

namespace WhaleDeck.Infrastructure.Persistence;

public sealed partial class WebsiteAcmeOrders
{
    public async Task<WebsiteAcmePage> ListAsync(string owner, Guid? after, CancellationToken token)
    {
        const int take = 20;
        var query = db.Set<WebsiteAcmeOrderRecord>().AsNoTracking().Where(row =>
            row.OwnerSubject == owner && row.Authority == Authority);
        if (after is { } cursor) query = query.Where(row => row.Id.CompareTo(cursor) > 0);
        var rows = await query.OrderBy(row => row.Id).Take(take + 1)
            .Select(row => new { row.Id, row.CertificateId, row.RequestSha256, row.ProtectedRequest, row.State, row.UpdatedAtUtc,
                Pending = row.ProtectedVerification != null, row.VerificationFailed, row.LeaseUntilUtc })
            .ToArrayAsync(token);
        var ids = rows.Where(r => r.State == "Stored").Select(r => r.CertificateId).Distinct().ToArray();
        var active = await db.WebsiteCertificates.AsNoTracking().Where(r => ids.Contains(r.Id) && r.OwnerSubject == owner &&
            r.State == "Active" && r.Origin == "Acme").ToDictionaryAsync(r => r.Id, r => r.Version, token);
        var preferences = await db.Set<WebsiteAcmeRenewalRecord>().AsNoTracking().Where(r => ids.Contains(r.CertificateId) &&
            r.OwnerSubject == owner).Select(r => new { r.CertificateId, r.Revision, r.State, r.DueAtUtc })
            .ToDictionaryAsync(r => r.CertificateId, token);
        var items = rows.Take(take).Select(row =>
        {
            var spec = ReadRequest(owner, row.Id, row.CertificateId, row.RequestSha256, row.ProtectedRequest);
            WebsiteRenewalView? renewal = null;
            if (row.State == "Stored" && active.GetValueOrDefault(row.CertificateId) == spec.ExpectedCertificateVersion + 1)
                renewal = preferences.TryGetValue(row.CertificateId, out var saved) ?
                    new(saved.Revision, saved.State, saved.DueAtUtc) : new(0, "Disabled", null);
            return new WebsiteAcmeOrderView(spec.Id, spec.SiteId, spec.CertificateId, spec.PublishedVersion,
                spec.ExpectedCertificateVersion, spec.Domains,
                DisplayState(row.State, row.Pending, row.VerificationFailed, row.LeaseUntilUtc, clock.GetUtcNow()), row.UpdatedAtUtc) { Renewal = renewal };
        }).ToArray();
        return new(items, rows.Length > take ? items[^1].Id : null);
    }

    // Never contact the CA from this transaction. The order ID doubles as the certificate change ID.
    public Task<WebsiteCertificateResult> StoreAsync(TerminalActor actor, Guid id, string displayName,
        WebsitePublicationPolicy policy, Func<CancellationToken, Task> authorize, CancellationToken token) =>
        StoreCore(actor, id, displayName, policy, authorize, null, token);

    public Task SaveRenewedAsync(WebsiteRenewalJob job, WebsitePublicationPolicy policy,
        Func<CancellationToken, Task> authorize, CancellationToken token) =>
        StoreCore(job.Approver, job.Request.Id, job.DisplayName, policy, authorize, job, token);

    private async Task LockPublication(string owner, CancellationToken ct)
    {
        await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(41307401)", ct);
        var lockName = "whaledeck:website-certificates:" + owner;
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({lockName},0))", ct);
    }

    private Task<WebsiteCertificateResult> StoreCore(TerminalActor actor, Guid id, string displayName,
        WebsitePublicationPolicy policy, Func<CancellationToken, Task> authorize, WebsiteRenewalJob? job, CancellationToken token)
    {
        if (id == Guid.Empty || string.IsNullOrWhiteSpace(displayName) || displayName.Length > 96 || displayName.Any(char.IsControl))
            throw new ArgumentException("WEBSITE_CERTIFICATE_INPUT_INVALID");
        var owner = actor.Subject;
        return Locked(owner, async ct =>
        {
            if (db.ChangeTracker.Entries<WebsiteCertificateRecord>().Any()) throw Conflict();
            var row = await Find(owner, id, ct) ?? throw new KeyNotFoundException("WEBSITE_ACME_NOT_FOUND");
            var request = Status(row).Request.Normalize();
            var digest = WebsiteCertificateManagement.Digest(JsonSerializer.Serialize(new
                { action = "StoreAcme", row.RequestSha256, displayName }));
            var repository = new WebsiteCertificateRepository(db, certificates, clock);
            if (row.State == "Stored")
            {
                var result = await repository.ReplayAsync(owner, actor.LoginBinding!, id, digest, ct) ?? throw Invalid();
                if (result.Certificate.Origin != "Acme" || result.Certificate.Id != request.CertificateId ||
                    result.Certificate.Version != request.ExpectedCertificateVersion + 1) throw Invalid();
                return result;
            }
            if (row.State != "Issued") throw new InvalidOperationException("WEBSITE_ACME_NOT_ISSUED");
            // Match the order of locks used by the website publication repository.
            await LockPublication(owner, ct);
            if (job is not null)
            {
                var current = await LoadAsync(job.Claim, ct);
                if (current.Approver.Subject != owner || current.Approver.LoginBinding != actor.LoginBinding ||
                    Digest(current.Request) != row.RequestSha256 || current.DisplayName != displayName) throw Conflict();
            }
            await authorize(ct);
            await RequireCurrentPublication(owner, request, policy, ct);
            if (await repository.ReplayAsync(owner, actor.LoginBinding!, id, digest, ct) is not null) throw Conflict();
            var scope = Scope(row);
            using var leaf = OpenKey(scope.CreateProtector("leaf"), row.ProtectedKey ?? throw Invalid());
            using var material = ReadIssued(row, scope, leaf);
            var info = material.Information;
            var now = clock.GetUtcNow();
            if (info.NotBeforeUtc > now || info.NotAfterUtc <= now || info.IpAddresses.Count != 0 ||
                !request.Domains.SequenceEqual(info.DnsNames.Order(StringComparer.Ordinal)))
                throw new InvalidOperationException("WEBSITE_ACME_CERTIFICATE_INVALID");
            using var certificate = X509Certificate2.CreateFromPem(material.ExportCertificateChainPem());
            await WebsiteCertificateRevocationStore.RequireAllowedAsync(db, owner, certificate, ct);
            var command = WebsiteCertificateManagement.ProtectMaterial(actor, id, request.CertificateId,
                request.ExpectedCertificateVersion, displayName, "Acme", digest, material, certificates);
            var snapshot = await repository.StageAsync(command, true, ct, renewing: job is not null);
            if (job is not null)
            {
                await RequireClaimAsync(job.Claim, ct);
                var renewal = await Renewal(owner, request.CertificateId, ct) ?? throw Conflict();
                db.Attach(renewal);
                renewal.SourceOrderId = id;
                Schedule(renewal, actor, Guid.NewGuid(), snapshot, policy);
                if (renewal.DueAtUtc <= now) throw Invalid();
                Notify(renewal, true);
                Audit(actor, id, "renewed");
            }
            db.Attach(row);
            row.State = "Stored";
            row.ProtectedKey = null;
            row.ProtectedOrder = null;
            row.ProtectedChain = null;
            if (row.UpdatedAtUtc < now) row.UpdatedAtUtc = now;
            Audit(actor, id, "stored");
            return new WebsiteCertificateResult(snapshot, false);
        }, authorize, token);
    }

    public async Task<WebsiteAcmeRoute> RouteAsync(TerminalActor actor, WebsiteAcmeRequest request,
        WebsitePublicationPolicy policy, CancellationToken token)
    {
        var spec = request.Normalize();
        var generation = await RequireCurrentPublication(actor.Subject, spec, policy, token);
        var sites = await new WebsitePublicationRepository(db, clock).Published(token);
        var plan = WebsitePublicationData.ApprovalPlan(sites, policy.Runtime.Allocation, policy.ProtectedListeners);
        if (plan.Generation != generation) throw Conflict();
        var route = new WebsiteAcmeRoute(actor.Subject, actor.LoginBinding!, spec, policy.Runtime.InstanceId,
            generation, WebsitePublicationData.Serialize(sites));
        await RequireRouteAsync(route, policy, token);
        return route;
    }

    public async Task RequireRouteAsync(WebsiteAcmeRoute route, WebsitePublicationPolicy policy, CancellationToken token)
    {
        var spec = route.Request;
        if (route.RuntimeInstanceId != policy.Runtime.InstanceId ||
            await RequireCurrentPublication(route.Owner, spec, policy, token) != route.Generation) throw Conflict();
        var target = await db.WebsiteCertificates.AsNoTracking().Where(row => row.Id == spec.CertificateId)
            .Select(row => new { row.OwnerSubject, row.Version, row.State }).SingleOrDefaultAsync(token);
        if (target is null ? spec.ExpectedCertificateVersion != 0 :
            target.OwnerSubject != route.Owner || target.State != "Active" || target.Version != spec.ExpectedCertificateVersion)
            throw new InvalidOperationException("WEBSITE_CERTIFICATE_CHANGED");
    }

    private async Task<string> RequireCurrentPublication(string owner, WebsiteAcmeRequest request, WebsitePublicationPolicy policy, CancellationToken token)
    {
        var host = await db.WebsitePublicationHosts.AsNoTracking().SingleAsync(token);
        var binding = policy.Runtime;
        if (host.HostResourceId != binding.HostResourceId || host.ContentRootId != binding.ContentRootId ||
            host.RuntimeInstanceId != binding.InstanceId || host.TopologySha256 != binding.TopologySha256)
            throw new InvalidOperationException("WEBSITE_PUBLICATION_RUNTIME_CHANGED");
        var runtime = new WebsiteRuntimeView(true, binding.Allocation, policy.SupportsTls);
        var current = await (from published in db.WebsitePublishedSites.AsNoTracking()
            join draft in db.WebsiteDrafts.AsNoTracking() on published.SiteId equals draft.Id
            join revision in db.WebsiteDraftRevisions.AsNoTracking() on published.DraftRevisionId equals revision.Id
            where published.SiteId == request.SiteId && published.IsActive && revision.SiteId == draft.Id &&
                draft.OwnerSubject == owner && revision.ActorSubject == owner
            select new { published.Version, revision.SnapshotJson, revision.SnapshotSha256 }).SingleOrDefaultAsync(token)
            ?? throw new InvalidOperationException("WEBSITE_ACME_PUBLICATION_CHANGED");
        var site = WebsiteDraftWrite.ReadSnapshot(current.SnapshotJson, current.SnapshotSha256);
        if (host.ActiveIntentId is not null || site.ContentRootId != binding.ContentRootId)
            throw new InvalidOperationException("WEBSITE_ACME_PUBLICATION_CHANGED");
        WebsiteHttp01.RequireRevision(site, current.Version, runtime, request);
        return host.Generation;
    }

    private static WebsiteCertificateMaterial ReadIssued(WebsiteAcmeOrderRecord row, IDataProtector scope, ECDsa leaf)
    {
        var pem = Encoding.ASCII.GetString(Unseal(scope, "chain", row.ProtectedChain ?? throw Invalid()));
        var key = leaf.ExportPkcs8PrivateKey();
        try { return WebsiteCertificateMaterial.ImportPkcs8(pem, key); }
        finally { CryptographicOperations.ZeroMemory(key); }
    }
}
