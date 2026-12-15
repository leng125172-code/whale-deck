using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using WhaleDeck.Application.Models;
using WhaleDeck.Application.Sites;
using WhaleDeck.Domain.Entities;

namespace WhaleDeck.Infrastructure.Persistence;

public sealed partial class WebsiteAcmeOrders
{
    private sealed record Grant(Guid Attempt, string? Name, string Login, string Instance, string Host, string Root,
        string Topology, string Fingerprint);

    private IDataProtector GrantScope(WebsiteAcmeRenewalRecord row) =>
        protection.CreateProtector(Purpose, "renewal", row.OwnerSubject, Authority,
            row.CertificateId.ToString("D"), row.SourceOrderId.ToString("D"),
            row.CertificateVersion.ToString(CultureInfo.InvariantCulture), row.Revision.ToString(CultureInfo.InvariantCulture),
            row.DueAtUtc!.Value.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture));

    private static WebsiteRenewalView Preference(WebsiteAcmeRenewalRecord? row) =>
        row is null ? new(0, "Disabled", null) : new(row.Revision, row.State, row.DueAtUtc);

    private Task<WebsiteAcmeRenewalRecord?> Renewal(string owner, Guid id, CancellationToken token) =>
        db.Set<WebsiteAcmeRenewalRecord>().AsNoTracking().SingleOrDefaultAsync(r =>
            r.OwnerSubject == owner && r.CertificateId == id, token);

    private async Task<WebsiteCertificateSnapshot> SourceCertificate(string owner, Guid id, long version, CancellationToken token)
    {
        var entry = await new WebsiteCertificateRepository(db, certificates, clock).FindAsync(owner, id, token);
        if (entry is not { KeyState: "stored", Certificate.Origin: "Acme" } || entry.Certificate.Version != version)
            throw Conflict();
        return entry.Certificate;
    }

    private async Task<WebsiteAcmeRequest> NextRequest(WebsiteAcmeRenewalRecord row, Guid attempt, CancellationToken token)
    {
        var order = await Find(row.OwnerSubject, row.SourceOrderId, token) ?? throw Conflict();
        var previous = Status(order).Request.Normalize();
        if (order.State != "Stored" || previous.CertificateId != row.CertificateId ||
            previous.ExpectedCertificateVersion + 1 != row.CertificateVersion) throw Conflict();
        var published = await db.WebsitePublishedSites.AsNoTracking().Where(r => r.SiteId == previous.SiteId && r.IsActive)
            .Select(r => r.Version).SingleOrDefaultAsync(token);
        if (published < 1) throw Conflict();
        return previous with { Id = attempt, PublishedVersion = published, ExpectedCertificateVersion = row.CertificateVersion };
    }

    public Task<WebsiteRenewalView> ChangeAsync(TerminalActor actor, WebsiteRenewalChange change,
        WebsitePublicationPolicy? policy, Func<CancellationToken, Task> authorize, CancellationToken token) =>
        Locked(actor.Subject, async ct =>
        {
            var row = await Renewal(actor.Subject, change.CertificateId, ct);
            if ((row?.Revision ?? 0) != change.Revision) throw Conflict();
            if (row is null)
            {
                if (!change.Enabled) throw Conflict();
                row = new() { OwnerSubject = actor.Subject, CertificateId = change.CertificateId };
                db.Add(row);
            }
            else db.Attach(row);
            if (change.Enabled)
            {
                if (policy is null || row.State == "Scheduled") throw Conflict();
                await LockPublication(actor.Subject, ct);
                var snapshot = await SourceCertificate(actor.Subject, change.CertificateId, change.CertificateVersion, ct);
                row.SourceOrderId = change.OrderId;
                row.CertificateVersion = change.CertificateVersion;
                var spec = await NextRequest(row, Guid.NewGuid(), ct);
                _ = await RouteAsync(actor, spec, policy, ct);
                if (await OpenOrder(actor.Subject, spec, ct)) throw Conflict();
                Schedule(row, actor, spec.Id, snapshot, policy);
            }
            else
            {
                if (row.State == "Disabled" || row.SourceOrderId != change.OrderId ||
                    row.CertificateVersion != change.CertificateVersion) throw Conflict();
                Stop(row, "Disabled");
            }
            Audit(actor, change.OrderId, change.Enabled ? "renewal-enabled" : "renewal-disabled");
            return Preference(row);
        }, authorize, token);

    private void Schedule(WebsiteAcmeRenewalRecord row, TerminalActor actor, Guid attempt,
        WebsiteCertificateSnapshot certificate, WebsitePublicationPolicy policy)
    {
        var info = certificate.Information;
        var runtime = policy.Runtime;
        var grant = new Grant(attempt, actor.Name, actor.LoginBinding, runtime.InstanceId, runtime.HostResourceId,
            runtime.ContentRootId, runtime.TopologySha256, info.Sha256);
        Stop(row, "Scheduled");
        row.CertificateVersion = certificate.Version;
        row.DueAtUtc = WebsiteAcmeRenewals.RenewalDate(info.NotBeforeUtc, info.NotAfterUtc);
        row.ProtectedGrant = GrantScope(row).CreateProtector("approval").Protect(JsonSerializer.SerializeToUtf8Bytes(grant));
    }

    private static void Stop(WebsiteAcmeRenewalRecord row, string state)
    {
        row.Revision = checked(row.Revision + 1);
        row.State = state;
        row.ProtectedGrant = null;
        row.DueAtUtc = null;
        row.Lease = null;
        row.LeaseUntilUtc = null;
    }

    public async Task<WebsiteRenewalClaim?> ClaimDueAsync(CancellationToken token)
    {
        var now = clock.GetUtcNow();
        var candidate = await db.Set<WebsiteAcmeRenewalRecord>().AsNoTracking()
            .Where(r => r.DueAtUtc <= now && (r.LeaseUntilUtc == null || r.LeaseUntilUtc <= now))
            .OrderBy(r => r.DueAtUtc).ThenBy(r => r.CertificateId)
            .Select(r => new { r.OwnerSubject, r.CertificateId }).FirstOrDefaultAsync(token);
        if (candidate is null) return null;
        return await Locked<WebsiteRenewalClaim?>(candidate.OwnerSubject, async ct =>
        {
            var row = await Renewal(candidate.OwnerSubject, candidate.CertificateId, ct);
            var start = clock.GetUtcNow();
            if (row?.State != "Scheduled" || row.DueAtUtc > start || row.LeaseUntilUtc > start) return null;
            db.Attach(row);
            row.Lease = Guid.NewGuid();
            row.LeaseUntilUtc = start.AddMinutes(16);
            return new(row.OwnerSubject, row.CertificateId, row.Revision, row.Lease.Value);
        }, _ => Task.CompletedTask, token);
    }

    public async Task RequireClaimAsync(WebsiteRenewalClaim claim, CancellationToken token)
    {
        var now = clock.GetUtcNow();
        if (!await db.Set<WebsiteAcmeRenewalRecord>().AnyAsync(r => r.CertificateId == claim.CertificateId &&
            r.OwnerSubject == claim.Owner && r.Revision == claim.Revision && r.State == "Scheduled" &&
            r.Lease == claim.Lease && r.LeaseUntilUtc > now && r.DueAtUtc <= now, token)) throw Conflict();
    }

    public async Task<WebsiteRenewalJob> LoadAsync(WebsiteRenewalClaim claim, CancellationToken token)
    {
        var row = await Renewal(claim.Owner, claim.CertificateId, token) ?? throw Conflict();
        await RequireClaimAsync(claim, token);
        if (row.Lease != claim.Lease || row.Revision != claim.Revision) throw Conflict();
        var grant = JsonSerializer.Deserialize<Grant>(Unseal(GrantScope(row), "approval", row.ProtectedGrant!)) ?? throw Invalid();
        var source = await SourceCertificate(claim.Owner, claim.CertificateId, row.CertificateVersion, token);
        if (grant.Fingerprint != source.Information.Sha256) throw Conflict();
        var spec = await NextRequest(row, grant.Attempt, token);
        var actor = new TerminalActor(claim.Owner, grant.Name, [], grant.Login, $"renewal-{grant.Attempt:N}", null);
        return new(claim, actor, spec, source.DisplayName, grant.Instance, grant.Host, grant.Root, grant.Topology);
    }

    public Task EndAsync(WebsiteRenewalClaim claim, bool interrupted, CancellationToken token) =>
        Locked(claim.Owner, async ct =>
        {
            var row = await Renewal(claim.Owner, claim.CertificateId, ct);
            if (row is null || row.Revision != claim.Revision || row.Lease != claim.Lease) return false;
            db.Attach(row);
            row.Lease = null;
            row.LeaseUntilUtc = null;
            if (!interrupted)
            {
                Stop(row, "Paused");
                Notify(row, false);
                db.AuditEvents.Add(new AuditEvent { ActorSubject = claim.Owner, TraceId = $"renewal-{claim.Lease:N}",
                    Action = "websites.acme.renewal-paused", Result = "Failed", TargetType = "website-acme",
                    TargetId = row.SourceOrderId.ToString("D"), OccurredAtUtc = clock.GetUtcNow() });
            }
            return true;
        }, _ => Task.CompletedTask, token);

    private void Notify(WebsiteAcmeRenewalRecord row, bool success)
    {
        var now = clock.GetUtcNow();
        db.NotificationEvents.Add(new NotificationEvent
        {
            SourceKey = FormattableString.Invariant($"website-renewal:{row.CertificateId:N}:{row.Revision}"),
            SourceId = row.CertificateId, SourceKind = "Certificate", Audience = "Subject", RecipientSubject = row.OwnerSubject,
            Severity = success ? "Info" : "Warning",
            MessageCode = success ? "WEBSITE_RENEWAL_SAVED" : "WEBSITE_RENEWAL_PAUSED",
            OccurredAtUtc = now, PublishedAtUtc = now, ExpiresAtUtc = now.AddDays(180)
        });
    }
}
