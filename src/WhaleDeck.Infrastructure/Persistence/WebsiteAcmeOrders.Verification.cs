using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using WhaleDeck.Application.Models;
using WhaleDeck.Application.Sites;
using WhaleDeck.Domain.Entities;

namespace WhaleDeck.Infrastructure.Persistence;

public sealed partial class WebsiteAcmeOrders
{
    // No cookies, access tokens, group claims or cached privileges are carried into the background scope.
    private sealed record Approval(string? Name, string Binding, string Trace, string Instance, string Generation,
        DateTimeOffset StartBefore)
    {
        public override string ToString() => "ACME approval [omitted]";
    }

    private static string DisplayState(string state, bool pending, bool failed, DateTimeOffset? until, DateTimeOffset now) =>
        pending ? until > now ? "Verifying" : "Queued" : failed ? "VerificationFailed" : state;

    public Task<WebsiteAcmeStatus> EnqueueAsync(TerminalActor actor, WebsiteAcmeRoute route,
        Func<CancellationToken, Task> authorize, CancellationToken token) =>
        Locked(actor.Subject, async ct =>
        {
            if (route.Owner != actor.Subject || route.LoginBinding != actor.LoginBinding) throw Conflict();
            var row = await Current(actor.Subject, route.Request.Id, Digest(route.Request), ct);
            if (row.State is "Issued" or "Stored" || row.ProtectedVerification is not null) return Status(row);
            var now = clock.GetUtcNow();
            if (row.State != "Ordered" || row.LeaseUntilUtc > now) throw Conflict();
            var approval = new Approval(actor.Name, actor.LoginBinding, actor.TraceId, route.RuntimeInstanceId,
                route.Generation, now.AddMinutes(30));
            row.ProtectedVerification = Scope(row).CreateProtector("verification")
                .Protect(JsonSerializer.SerializeToUtf8Bytes(approval));
            row.VerificationFailed = false;
            row.Lease = null;
            row.LeaseUntilUtc = null;
            row.UpdatedAtUtc = now;
            Audit(actor, row.Id, "queued");
            return Status(row);
        }, authorize, token);

    public async Task<WebsiteAcmeVerification?> ClaimAsync(CancellationToken token)
    {
        var now = clock.GetUtcNow();
        var candidate = await db.Set<WebsiteAcmeOrderRecord>().AsNoTracking()
            .Where(r => r.Authority == Authority && r.ProtectedVerification != null &&
                (r.LeaseUntilUtc == null || r.LeaseUntilUtc <= now))
            .OrderBy(r => r.UpdatedAtUtc).ThenBy(r => r.Id)
            .Select(r => new { r.OwnerSubject, r.Id }).FirstOrDefaultAsync(token);
        if (candidate is null) return null;
        var owner = candidate.OwnerSubject;
        return await Locked<WebsiteAcmeVerification?>(owner, async ct =>
        {
            var row = await Find(owner, candidate.Id, ct);
            var start = clock.GetUtcNow();
            if (row?.ProtectedVerification is null || row.Authority != Authority || row.State != "Ordered" ||
                row.LeaseUntilUtc > start) return null;
            db.Attach(row);
            Approval approval;
            WebsiteAcmeRequest request;
            try
            {
                approval = JsonSerializer.Deserialize<Approval>(Unseal(Scope(row), "verification", row.ProtectedVerification))
                    ?? throw Invalid();
                if (approval.StartBefore <= start) throw Invalid();
                request = Status(row).Request;
            }
            catch (Exception error) when (error is JsonException or InvalidOperationException)
            {
                // Damaged or expired approvals cannot hold up later work. Never reuse their identity.
                EndAttempt(row, false);
                db.AuditEvents.Add(new AuditEvent
                {
                    ActorSubject = owner, TraceId = Guid.NewGuid().ToString("N"), Action = "websites.acme.approval_invalid", Result = "Failed",
                    TargetType = "website-acme", TargetId = row.Id.ToString("D"), OccurredAtUtc = start
                });
                return null;
            }
            var actor = new TerminalActor(owner, approval.Name, [], approval.Binding, approval.Trace, null);
            var lease = Guid.NewGuid();
            row.Lease = lease;
            row.LeaseUntilUtc = start.AddMinutes(12);
            row.UpdatedAtUtc = start;
            Audit(actor, row.Id, "verifying");
            return new(actor, request, lease, approval.Instance, approval.Generation);
        }, _ => Task.CompletedTask, token);
    }

    public Task FinishAttemptAsync(WebsiteAcmeVerification job, bool interrupted, CancellationToken token) =>
        Locked(job.Actor.Subject, async ct =>
        {
            var row = await Find(job.Actor.Subject, job.Request.Id, ct);
            if (row?.Lease != job.Lease || row.ProtectedVerification is null) return false;
            db.Attach(row);
            EndAttempt(row, interrupted);
            Audit(job.Actor, row.Id, interrupted ? "interrupted" : "verification_failed", interrupted ? "Interrupted" : "Failed");
            return true;
        }, _ => Task.CompletedTask, token);

    private void EndAttempt(WebsiteAcmeOrderRecord row, bool interrupted)
    {
        row.Lease = null;
        row.LeaseUntilUtc = null;
        row.UpdatedAtUtc = clock.GetUtcNow();
        if (interrupted) return;
        row.ProtectedVerification = null;
        row.VerificationFailed = true;
    }
}
