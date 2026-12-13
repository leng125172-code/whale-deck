using Grpc.Core;
using WhaleDeck.Application.Models;
using WhaleDeck.Application.Sites;
using WhaleDeck.Domain.Entities;

namespace WhaleDeck.IntegrationTests.Api;

public sealed partial class WebsiteHttpTests
{
    /// <summary>Recording contracts only. SQL/Agent effects are tested separately with their actual dependencies.</summary>
    private sealed class Backend : IWebsiteDraftRepository, IWebsitePublicationRepository, IWebsitePublicationPlanningRepository,
        IWebsitePublicationStatusRepository, IWebsitePublicationPolicySource
    {
        public IWebsitePublicationPlanProtector Protector { get; set; } = null!;
        public int PolicyCalls { get; private set; }
        public int Writes { get; private set; }
        public int Confirmations { get; private set; }
        public int Resolutions { get; private set; }
        public WebsiteDraftWrite? LastWrite { get; private set; }
        public WebsitePublicationCommand? LastPlan { get; private set; }
        public WebsiteDraftSnapshot? Draft { get; private set; }
        public bool Unavailable { get; set; }
        public Func<Task>? DuringPolicy { get; set; }
        public Func<Task>? DuringWrite { get; set; }
        private WebsitePublicationPlan? _plan;
        private WebsitePublicationView? _publication;
        public async Task<WebsitePublicationPolicy> GetWebsitePublicationPolicyAsync(CancellationToken token)
        {
            PolicyCalls++;
            if (DuringPolicy is not null) await DuringPolicy();
            if (Unavailable) throw new RpcException(new(StatusCode.Unavailable, "private-agent-detail-must-not-leak"));
            var plan = StaticSiteRuntimePlan.CreateAllocated(StaticSiteConfiguration.Create([], []), [new("127.0.0.1", 18981)]);
            return new(WebsiteRuntimeBinding.Create("whaledeck.sites", "whaledeck.files.sites", new('f', 64),
                plan.TopologySha256, plan.Bindings.Select(binding => binding.Host).ToArray()), [new("0.0.0.0", 18080)]);
        }
        public async Task<WebsiteDraftWriteResult> WriteAsync(WebsiteDraftWrite command, IReadOnlyList<SiteListener> reserved,
            Func<CancellationToken, Task> authorize, CancellationToken token)
        {
            await authorize(token);
            if (DuringWrite is not null) await DuringWrite();
            await authorize(token);
            Writes++; LastWrite = command;
            Draft = new(command.Routing.Id, command.DisplayName, command.ContentRootId, command.Routing, command.ExpectedVersion + 1,
                command.ExpectedVersion + 1, "Draft", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
            return new(Draft, Guid.NewGuid(), false);
        }
        public Task<WebsiteDraftSnapshot?> FindOwnedAsync(string subject, Guid siteId, CancellationToken token) =>
            Task.FromResult(subject == "owner" && Draft?.SiteId == siteId ? Draft : null);
        public Task<IReadOnlyList<WebsiteDraftSnapshot>> ListOwnedAsync(string subject, int take, CancellationToken token) => throw new NotSupportedException();
        public Task<WebsiteDraftSnapshot?> FindRevisionOwnedAsync(string subject, Guid siteId, long version, CancellationToken token) => throw new NotSupportedException();
        public async Task<WebsiteDraftPage> ListOwnedDraftsAsync(TerminalActor actor, Guid? after, int take, Func<CancellationToken, Task> authorize, CancellationToken token)
        {
            await authorize(token);
            return new(actor.Subject == "owner" && Draft is not null ? [Draft] : [], null);
        }
        public async Task<WebsitePublicationStatus?> FindOwnedStatusAsync(TerminalActor actor, Guid siteId, Func<CancellationToken, Task> authorize, CancellationToken token)
        {
            await authorize(token);
            return actor.Subject == "owner" && Draft?.SiteId == siteId ? new(Draft, 0, 0, null, false, null, null) : null;
        }
        public async Task<WebsitePublicationPlan> PrepareAsync(WebsitePublicationCommand command, IReadOnlyList<SiteListener> reserved,
            Func<CancellationToken, Task> authorize, CancellationToken token)
        {
            await authorize(token); LastPlan = command;
            _plan = new() { Id = command.Id, SiteId = command.SiteId, IdempotencyKey = command.IdempotencyKey,
                ActorSubject = command.ActorSubject, LoginBinding = command.LoginBinding, RequestSha256 = command.RequestSha256,
                PlanJson = "{}", PlanSha256 = new('c', 64), CreatedAtUtc = DateTimeOffset.UtcNow, ExpiresAtUtc = DateTimeOffset.UtcNow.AddMinutes(5) };
            return _plan;
        }
        public async Task<WebsitePublicationView> ConfirmAsync(TerminalActor actor, WebsitePublicationPlanClaims claims, WebsiteRuntimeBinding runtime,
            IReadOnlyList<SiteListener> reserved, Func<CancellationToken, Task> authorize, CancellationToken token)
        {
            await authorize(token); Confirmations++;
            _publication = new(claims.Id, _plan!.SiteId, "Publish", "Queued", 0, 0, 0, null, false);
            return _publication;
        }
        public async Task<WebsitePublicationRegistrationView> ResolveAsync(TerminalActor actor, WebsitePublicationPlanClaims claims,
            Func<CancellationToken, Task> authorize, CancellationToken token)
        {
            await authorize(token); Resolutions++;
            return new(_publication is null ? "Ready" : "Registered", _publication);
        }
        public Task<WebsitePublicationView?> FindOwnedAsync(TerminalActor actor, Guid id, CancellationToken token) =>
            Task.FromResult(_publication?.Id == id && _plan?.ActorSubject == actor.Subject && _plan.LoginBinding == actor.LoginBinding ? _publication : null);
        public async Task<WebsitePublicationView> CancelQueuedAsync(TerminalActor actor, Guid id, long version,
            Func<CancellationToken, Task> authorize, CancellationToken token)
        {
            await authorize(token);
            return _publication! with { State = "Cancelled", Version = version + 1 };
        }
        public Task<WebsitePublicationView> EnqueueAsync(WebsitePublicationCommand command, IReadOnlyList<SiteListener> reserved, Func<CancellationToken, Task> authorize, CancellationToken token) => throw new NotSupportedException("HTTP_MUST_NOT_ENQUEUE_UNCONFIRMED");
        public Task<WebsitePublicationLease> StartAsync(TerminalActor actor, Guid id, long version, Func<CancellationToken, Task> authorize, CancellationToken token) => throw new NotSupportedException("HTTP_MUST_NOT_EXECUTE");
        public Task<WebsitePublicationLease> StartConfirmedAsync(TerminalActor actor, Guid id, long version, Func<CancellationToken, Task> authorize, CancellationToken token) => throw new NotSupportedException("HTTP_MUST_NOT_EXECUTE");
        public Task<WebsitePublicationLease> ReadConfirmedExecutionAsync(TerminalActor actor, Guid id, Func<CancellationToken, Task> authorize, CancellationToken token) => throw new NotSupportedException("HTTP_MUST_NOT_EXECUTE");
        public Task<WebsitePublicationView> FinishAsync(TerminalActor actor, Guid id, Guid lease, WebsitePublicationReceipt receipt, Func<CancellationToken, Task> authorize, CancellationToken token) => throw new NotSupportedException("HTTP_MUST_NOT_EXECUTE");
    }
}
