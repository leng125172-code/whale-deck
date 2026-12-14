using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using WhaleDeck.Application.Models;
using WhaleDeck.Application.Sites;
using WhaleDeck.Domain.Entities;

namespace WhaleDeck.Infrastructure.Persistence;

public sealed partial class WebsitePublicationRepository
{
    public Task<WebsitePublicationPlan> PrepareAsync(WebsitePublicationCommand command, IReadOnlyList<SiteListener> protectedListeners,
        Func<CancellationToken, Task> authorize, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(command); ArgumentNullException.ThrowIfNull(protectedListeners);
        var reserved = protectedListeners.ToArray();
        WebsiteDraftSnapshot? selectedTls = null;
        DateTimeOffset? deliveryDeadline = null;
        return Transaction(async () =>
        {
            selectedTls = null;
            deliveryDeadline = null;
            var prior = await db.WebsitePublicationPlans.SingleOrDefaultAsync(row => row.ActorSubject == command.ActorSubject && row.IdempotencyKey == command.IdempotencyKey, token);
            if (prior is not null)
            {
                if (prior.Id != command.Id || prior.LoginBinding != command.LoginBinding || prior.RequestSha256 != command.RequestSha256)
                    throw new InvalidOperationException("WEBSITE_PUBLICATION_IDEMPOTENCY_CONFLICT");
                _ = WebsitePublicationApproval.Read(prior);
                return prior; // Never renew an expired, registered, or stale plan with the same key.
            }
            if (await db.WebsitePublicationIntents.AnyAsync(row => row.ActorSubject == command.ActorSubject && row.IdempotencyKey == command.IdempotencyKey, token))
                throw new InvalidOperationException("WEBSITE_PUBLICATION_IDEMPOTENCY_CONFLICT");
            var now = Now();
            if (await db.WebsitePublicationPlans.CountAsync(row => row.ActorSubject == command.ActorSubject && row.State == "Ready" && row.ExpiresAtUtc > now, token) >= 128)
                throw new InvalidOperationException("WEBSITE_PUBLICATION_PLAN_LIMIT");
            var (_, intent) = await BuildIntent(command, reserved, token);
            if (command.Action == "Publish") selectedTls = WebsitePublicationData.Read(intent.TargetJson, intent.TargetSha256)
                .Single(site => site.Draft.SiteId == command.SiteId).Draft;
            var json = WebsitePublicationApproval.From(command, intent).Serialize();
            if (System.Text.Encoding.UTF8.GetByteCount(json) > 32768) throw WebsitePublicationData.Invalid();
            var row = new WebsitePublicationPlan { Id = command.Id, SiteId = command.SiteId, IdempotencyKey = command.IdempotencyKey,
                ActorSubject = command.ActorSubject, LoginBinding = command.LoginBinding, RequestSha256 = command.RequestSha256,
                PlanJson = json, PlanSha256 = WebsiteDraftWrite.Hash(json), CreatedAtUtc = now, ExpiresAtUtc = now.AddMinutes(5) };
            db.WebsitePublicationPlans.Add(row);
            string? deliverySha256 = null;
            if (selectedTls?.Tls is not null)
            {
                deliverySha256 = await StoreDelivery(row, selectedTls, token);
                deliveryDeadline = row.ExpiresAtUtc;
            }
            PlanAudit(command, row, "Prepared", now, deliverySha256);
            return row;
        }, authorize, token, async ct =>
        {
            if (selectedTls is not null) await ValidateSelectedTls(command.ActorSubject, selectedTls, ct);
            if (deliveryDeadline is not null && deliveryDeadline <= Now())
                throw new InvalidOperationException("WEBSITE_PUBLICATION_PLAN_EXPIRED");
        });
    }

    public Task<WebsitePublicationView> ConfirmAsync(TerminalActor actor, WebsitePublicationPlanClaims claims,
        WebsiteRuntimeBinding runtime, IReadOnlyList<SiteListener> protectedListeners, Func<CancellationToken, Task> authorize, CancellationToken token)
        => ConfirmCore(actor, claims, runtime, protectedListeners, authorize, false, token);

    public Task<WebsitePublicationView> ConfirmTlsAsync(TerminalActor actor, WebsitePublicationPlanClaims claims,
        WebsitePublicationPolicy policy, Func<CancellationToken, Task> authorize, CancellationToken token)
        => ConfirmCore(actor, claims, policy.Runtime, policy.ProtectedListeners, authorize, policy.SupportsTls, token);

    private Task<WebsitePublicationView> ConfirmCore(TerminalActor actor, WebsitePublicationPlanClaims claims,
        WebsiteRuntimeBinding runtime, IReadOnlyList<SiteListener> protectedListeners, Func<CancellationToken, Task> authorize,
        bool supportsTls, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(runtime); ArgumentNullException.ThrowIfNull(protectedListeners);
        var reserved = protectedListeners.ToArray();
        DateTimeOffset? registrationDeadline = null;
        WebsiteDraftSnapshot? selectedTls = null;
        return Transaction(async () =>
        {
            selectedTls = null;
            registrationDeadline = null;
            var row = await OwnedPlan(actor, claims, token);
            if (row.State == "Registered") return await Registered(row, token);
            if (row.State != "Ready" || row.ExpiresAtUtc <= Now() || Now() < row.CreatedAtUtc) throw new InvalidOperationException("WEBSITE_PUBLICATION_PLAN_EXPIRED");
            var approval = WebsitePublicationApproval.Read(row); var command = approval.Command(actor);
            if (JsonSerializer.Serialize(runtime, WebsitePublicationData.Json) != JsonSerializer.Serialize(command.Runtime, WebsitePublicationData.Json))
                throw new InvalidOperationException("WEBSITE_PUBLICATION_RUNTIME_CHANGED");
            var (host, intent) = await BuildIntent(command, reserved, token);
            if (WebsitePublicationApproval.From(command, intent).Serialize() != row.PlanJson)
                throw new InvalidOperationException("WEBSITE_PUBLICATION_PLAN_CHANGED");
            if (command.Action == "Publish") selectedTls = WebsitePublicationData.Read(intent.TargetJson, intent.TargetSha256)
                .Single(site => site.Draft.SiteId == command.SiteId).Draft;
            await RequireDelivery(row, token);
            registrationDeadline = row.ExpiresAtUtc;
            var view = Queue(command, host, intent, supportsTls);
            row.State = "Registered"; row.SettledAtUtc = Now(); PlanAudit(command, row, "Confirmed", row.SettledAtUtc.Value);
            return view;
        }, async ct =>
        {
            await authorize(ct);
            // The second check runs after SaveChanges, before commit, while the registration gate is held.
            // Expiry during a slow authorization/save cannot enqueue late work.
            if (registrationDeadline is not null && registrationDeadline <= Now())
                throw new InvalidOperationException("WEBSITE_PUBLICATION_PLAN_EXPIRED");
        }, token, async ct =>
        {
            if (selectedTls is not null) await ValidateSelectedTls(actor.Subject, selectedTls, ct);
            if (registrationDeadline is not null && registrationDeadline <= Now())
                throw new InvalidOperationException("WEBSITE_PUBLICATION_PLAN_EXPIRED");
        });
    }

    public Task<WebsitePublicationRegistrationView> ResolveAsync(TerminalActor actor, WebsitePublicationPlanClaims claims,
        Func<CancellationToken, Task> authorize, CancellationToken token) => Transaction(async () =>
        {
            var row = await OwnedPlan(actor, claims, token);
            if (row.State == "Registered") return new WebsitePublicationRegistrationView("Registered", await Registered(row, token));
            if (row.State == "Ready" && row.ExpiresAtUtc <= Now())
            {
                row.State = "Expired"; row.SettledAtUtc = Now();
                PlanAudit(WebsitePublicationApproval.Read(row).Command(actor), row, "Expired", row.SettledAtUtc.Value);
            }
            // Ready is explicitly inconclusive. Expired is a durable refusal of this exact key/plan.
            return new WebsitePublicationRegistrationView(row.State, null);
        }, authorize, token);

    private async Task<WebsitePublicationPlan> OwnedPlan(TerminalActor actor, WebsitePublicationPlanClaims claims, CancellationToken token)
    {
        Actor(actor); ArgumentNullException.ThrowIfNull(claims);
        if (claims.ActorSubject != actor.Subject || claims.LoginBinding != actor.LoginBinding) throw WebsitePublicationData.Invalid();
        var row = await db.WebsitePublicationPlans.SingleOrDefaultAsync(row => row.Id == claims.Id && row.ActorSubject == actor.Subject && row.LoginBinding == actor.LoginBinding, token)
            ?? throw new KeyNotFoundException("WEBSITE_PUBLICATION_PLAN_NOT_FOUND");
        if (claims.PlanSha256 != row.PlanSha256 || claims.ExpiresAtUtc != row.ExpiresAtUtc) throw WebsitePublicationData.Invalid();
        _ = WebsitePublicationApproval.Read(row); return row;
    }

    private async Task<WebsitePublicationView> Registered(WebsitePublicationPlan row, CancellationToken token)
    {
        var intent = await db.WebsitePublicationIntents.SingleAsync(intent => intent.Id == row.Id, token); Validate(intent);
        if (intent.RequestSha256 != row.RequestSha256 || intent.ActorSubject != row.ActorSubject || intent.LoginBinding != row.LoginBinding)
            throw WebsitePublicationData.Invalid();
        return View(intent, true);
    }
    private void PlanAudit(WebsitePublicationCommand command, WebsitePublicationPlan row, string result, DateTimeOffset now, string? deliverySha256 = null) =>
        db.AuditEvents.Add(new() { ActorSubject = command.ActorSubject, TraceId = command.TraceId, Action = "websites.publication.plan",
            TargetType = "Website", TargetId = command.SiteId.ToString("D"), Result = result, OccurredAtUtc = now,
            DetailJson = deliverySha256 is null ? JsonSerializer.Serialize(new { operationId = row.Id, planSha256 = row.PlanSha256 }) :
                JsonSerializer.Serialize(new { operationId = row.Id, planSha256 = row.PlanSha256, deliverySha256 }) });
}
