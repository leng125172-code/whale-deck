using System.Text.Json;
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
        public string? FailedStage { get; set; }
        public WebsitePublicationPolicy? AcmePolicy { get; set; }
        public bool SupportsTls { get; set; }
        public Func<Task>? DuringPolicy { get; set; }
        public Func<Task>? DuringWrite { get; set; }
        private WebsitePublicationPlan? _plan;
        private WebsitePublicationView? _publication;
        public async Task<WebsitePublicationPolicy> GetWebsitePublicationPolicyAsync(CancellationToken token)
        {
            PolicyCalls++;
            if (DuringPolicy is not null) await DuringPolicy();
            if (Unavailable)
            {
                var error = new RpcException(new(StatusCode.Unavailable, "private-agent-detail-must-not-leak"));
                if (FailedStage is not null) error.Data["WebsitePolicyStage"] = FailedStage;
                throw error;
            }
            if (AcmePolicy is not null) return AcmePolicy;
            var plan = StaticSiteRuntimePlan.CreateAllocated(StaticSiteConfiguration.Create([], []), [new("127.0.0.1", 18981)]);
            return new(WebsiteRuntimeBinding.Create("whaledeck.sites", "whaledeck.files.sites", new('f', 64),
                plan.TopologySha256, plan.Bindings.Select(binding => binding.Host).ToArray()), [new("0.0.0.0", 18080)], SupportsTls);
        }
        public async Task<WebsiteDraftWriteResult> WriteAsync(WebsiteDraftWrite command, IReadOnlyList<SiteListener> reserved,
            Func<CancellationToken, Task> authorize, CancellationToken token)
        {
            await authorize(token);
            if (DuringWrite is not null) await DuringWrite();
            await authorize(token);
            Writes++; LastWrite = command;
            Draft = new(command.Routing.Id, command.DisplayName, command.ContentRootId, command.Routing, command.ExpectedVersion + 1,
                command.ExpectedVersion + 1, "Draft", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow,
                command.Tls is null ? null : new(command.Tls.CertificateId, command.Tls.CertificateVersion, new('d', 64), command.Tls.Listeners));
            _revision = Guid.NewGuid();
            return new(Draft, _revision, false);
        }
        private Guid _revision;
        public Action? DuringReceipt { get; set; }
        public Task<WebsiteDraftSaveReceipt?> FindSaveAsync(string subject, string binding, Guid siteId, Guid key, CancellationToken token)
        {
            DuringReceipt?.Invoke();
            return Task.FromResult<WebsiteDraftSaveReceipt?>(LastWrite is { Action: "Create" or "Replace" } command &&
                command.ActorSubject == subject && command.LoginBinding == binding && command.Routing.Id == siteId &&
                command.IdempotencyKey == key ? new(siteId, _revision, command.ExpectedVersion + 1) : null);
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
            var runtime = command.Runtime;
            var approval = new WebsitePublicationApproval(command.Id, command.SiteId, command.IdempotencyKey, command.ActorSubject, command.LoginBinding,
                command.DraftVersion, command.ExpectedPublishedVersion, command.ExpectedHostVersion, command.Action, runtime.HostResourceId,
                runtime.ContentRootId, runtime.InstanceId, runtime.TopologySha256, runtime.Allocation, Guid.NewGuid(), new('a', 64), new('b', 64),
                new('c', 64), new('d', 64), Draft?.Tls);
            var json = JsonSerializer.Serialize(approval, WebsitePublicationData.Json);
            _plan = new() { Id = command.Id, SiteId = command.SiteId, IdempotencyKey = command.IdempotencyKey,
                ActorSubject = command.ActorSubject, LoginBinding = command.LoginBinding, RequestSha256 = command.RequestSha256,
                PlanJson = json, PlanSha256 = WebsiteDraftWrite.Hash(json), CreatedAtUtc = DateTimeOffset.UtcNow, ExpiresAtUtc = DateTimeOffset.UtcNow.AddMinutes(5) };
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
