using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using WhaleDeck.Application.Models;
using WhaleDeck.Application.Sites;
using WhaleDeck.Domain.Entities;

namespace WhaleDeck.Infrastructure.Persistence;

/// <summary>Single-host publication metadata. No listener, file write or Agent call happens here.</summary>
public sealed partial class WebsitePublicationRepository(PlatformDbContext db, TimeProvider clock,
    IWebsiteCertificateKeyProtector? certificateProtector = null, IWebsiteCertificateRuntimeSealer? runtimeSealer = null)
    : IWebsiteHomepageSource, IWebsitePublicationRepository, IWebsitePublicationPlanningRepository, IWebsitePublicationStatusRepository, IWebsitePublicationCertificateSource, IWebsiteTlsPublicationRepository
{
    public Task<WebsitePublicationView> EnqueueAsync(WebsitePublicationCommand command, IReadOnlyList<SiteListener> protectedListeners,
        Func<CancellationToken, Task> authorize, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(command); ArgumentNullException.ThrowIfNull(protectedListeners);
        var reserved = protectedListeners.ToArray();
        return Transaction(async () =>
        {
            var prior = await db.WebsitePublicationIntents.SingleOrDefaultAsync(row => row.ActorSubject == command.ActorSubject &&
                row.IdempotencyKey == command.IdempotencyKey, token);
            if (prior is not null)
            {
                if (prior.Id != command.Id || prior.RequestSha256 != command.RequestSha256 || prior.LoginBinding != command.LoginBinding)
                    throw new InvalidOperationException("WEBSITE_PUBLICATION_IDEMPOTENCY_CONFLICT");
                Validate(prior); return View(prior, true);
            }
            if (await db.WebsitePublicationPlans.AnyAsync(row => row.Id == command.Id, token))
                throw new InvalidOperationException("WEBSITE_PUBLICATION_CONFIRMATION_REQUIRED");
            var (host, intent) = await BuildIntent(command, reserved, token);
            return Queue(command, host, intent);
        }, authorize, token);
    }

    private async Task<(WebsitePublicationHost Host, WebsitePublicationIntent Intent)> BuildIntent(WebsitePublicationCommand command,
        IReadOnlyList<SiteListener> reserved, CancellationToken token)
    {
        var host = await db.WebsitePublicationHosts.SingleAsync(token);
        if (host.ActiveIntentId is not null) throw new InvalidOperationException("WEBSITE_PUBLICATION_HOST_BUSY");
        if (host.PublishedVersion != command.ExpectedHostVersion || host.PublishedVersion == long.MaxValue || host.Version == long.MaxValue)
            throw Unavailable();
        var runtime = command.Runtime;
        if (host.RuntimeInstanceId is not null && (host.RuntimeInstanceId != runtime.InstanceId || host.HostResourceId != runtime.HostResourceId ||
            host.ContentRootId != runtime.ContentRootId || host.TopologySha256 != runtime.TopologySha256))
            throw new InvalidOperationException("WEBSITE_PUBLICATION_RUNTIME_CHANGED");
        var draft = await db.WebsiteDrafts.AsNoTracking().SingleOrDefaultAsync(row => row.Id == command.SiteId && row.OwnerSubject == command.ActorSubject, token);
        if (draft is null || draft.State != "Draft" || draft.Version != command.DraftVersion || draft.ContentRootId != runtime.ContentRootId)
            throw Unavailable();
        var current = (await new WebsiteDraftRepository(db, clock).Snapshots([draft], token))[0];
        var published = await db.WebsitePublishedSites.SingleOrDefaultAsync(row => row.SiteId == command.SiteId, token);
        if ((published?.Version ?? 0) != command.ExpectedPublishedVersion || command.Action == "Unpublish" && published?.IsActive != true)
            throw Unavailable();
        var before = await Published(token);
        var beforePlan = WebsitePublicationData.ApprovalPlan(before, runtime.Allocation, reserved);
        if (host.PublishedVersion == 0 ? host.Generation != WebsitePublicationData.Bootstrap || before.Length != 0 : host.Generation != beforePlan.Generation)
            throw new InvalidOperationException("WEBSITE_PUBLICATION_HOST_INCONSISTENT");
        var revision = command.Action == "Publish"
            ? await db.WebsiteDraftRevisions.AsNoTracking().SingleAsync(row => row.SiteId == draft.Id && row.SiteVersion == current.Version, token)
            : await db.WebsiteDraftRevisions.AsNoTracking().SingleAsync(row => row.Id == published!.DraftRevisionId, token);
        var selected = new WebsitePublicationSite(revision.Id, WebsiteDraftWrite.ReadSnapshot(revision.SnapshotJson, revision.SnapshotSha256));
        if (command.Action == "Publish") await ValidateSelectedTls(command.ActorSubject, selected.Draft, token);
        var target = before.Where(site => site.Draft.SiteId != command.SiteId).ToList();
        if (command.Action == "Publish") target.Add(selected);
        var plan = WebsitePublicationData.ApprovalPlan(target, runtime.Allocation, reserved);
        if (target.Any(site => site.Draft.ContentRootId != runtime.ContentRootId)) throw new InvalidOperationException("WEBSITE_PUBLICATION_ROOT_CHANGED");
        if (command.Action == "Publish")
        {
            var drafts = await db.WebsiteDrafts.AsNoTracking().Where(row => row.State == "Draft").OrderBy(row => row.Id).Take(513).ToArrayAsync(token);
            var snapshots = await new WebsiteDraftRepository(db, clock).Snapshots(drafts, token);
            foreach (var peer in snapshots.Where(site => site.SiteId != command.SiteId))
                _ = StaticSiteConfiguration.Create([selected.Draft.Routing, peer.Routing], reserved);
        }
        var key = command.IdempotencyKey.ToString("D");
        if (await db.OperationJobs.AnyAsync(row => row.ActorSubject == command.ActorSubject && row.IdempotencyKey == key, token))
            throw new InvalidOperationException("WEBSITE_PUBLICATION_IDEMPOTENCY_CONFLICT");
        var now = Now();
        var beforeJson = WebsitePublicationData.Serialize(before); var targetJson = WebsitePublicationData.Serialize(target);
        var intent = new WebsitePublicationIntent
        {
            Id = command.Id, SiteId = command.SiteId, DraftRevisionId = revision.Id, IdempotencyKey = command.IdempotencyKey,
            ActorSubject = command.ActorSubject, LoginBinding = command.LoginBinding, TraceId = command.TraceId, Action = command.Action,
            RequestSha256 = command.RequestSha256, HostResourceId = runtime.HostResourceId, ContentRootId = runtime.ContentRootId,
            RuntimeInstanceId = runtime.InstanceId, TopologySha256 = runtime.TopologySha256, ExpectedHostVersion = command.ExpectedHostVersion,
            ExpectedPublishedVersion = command.ExpectedPublishedVersion, PreviousGeneration = host.Generation, TargetGeneration = plan.Generation,
            AllocationJson = JsonSerializer.Serialize(runtime.Allocation, WebsitePublicationData.Json), BeforeJson = beforeJson,
            BeforeSha256 = WebsiteDraftWrite.Hash(beforeJson), TargetJson = targetJson, TargetSha256 = WebsiteDraftWrite.Hash(targetJson), CreatedAtUtc = now
        };
        return (host, intent);
    }

    private static void RequireRoutingSupport(WebsitePublicationIntent intent, WebsitePublicationPolicy? policy)
    {
        if (policy is { SupportsTransferLimits: true, SupportsHttpsRedirect: true }) return;
        // Even a removal must be able to restore the previous configuration on failure.
        foreach (var site in WebsitePublicationData.Read(intent.BeforeJson, intent.BeforeSha256)
            .Concat(WebsitePublicationData.Read(intent.TargetJson, intent.TargetSha256)))
        {
            if (site.Draft.Routing.TransferLimits is not null && policy?.SupportsTransferLimits != true)
                throw new InvalidOperationException("WEBSITE_TRANSFER_LIMITS_UNAVAILABLE");
            if (site.Draft.Routing.HttpsRedirect is not null && policy?.SupportsHttpsRedirect != true)
                throw new InvalidOperationException("WEBSITE_HTTPS_REDIRECT_UNAVAILABLE");
        }
    }

    private WebsitePublicationView Queue(WebsitePublicationCommand command, WebsitePublicationHost host, WebsitePublicationIntent intent, WebsitePublicationPolicy? policy = null)
    {
        RequireRoutingSupport(intent, policy);
        if (policy?.SupportsTls != true && RequiresTls(intent))
            throw new InvalidOperationException("WEBSITE_HTTPS_PUBLICATION_UNAVAILABLE");
        var runtime = command.Runtime; var key = command.IdempotencyKey.ToString("D"); var now = intent.CreatedAtUtc;
        db.WebsitePublicationIntents.Add(intent);
        host.HostResourceId = runtime.HostResourceId; host.ContentRootId = runtime.ContentRootId;
        host.RuntimeInstanceId = runtime.InstanceId; host.TopologySha256 = runtime.TopologySha256;
        host.ActiveIntentId = intent.Id; host.Version++;
        var targetDraftVersion = command.Action == "Publish" ? command.DraftVersion :
            WebsitePublicationData.Read(intent.BeforeJson, intent.BeforeSha256).Single(site => site.Draft.SiteId == command.SiteId).Draft.Version;
        var job = new OperationJob { Id = intent.Id, JobType = "websites." + command.Action.ToLowerInvariant(), ActorSubject = intent.ActorSubject,
            ResourceId = intent.SiteId, IdempotencyKey = key, Phase = "AwaitingWebsitePublication", CreatedAtUtc = now,
            RequestJson = JsonSerializer.Serialize(new { siteId = intent.SiteId, action = intent.Action, targetDraftVersion }) };
        db.OperationJobs.Add(job);
        db.OutboxMessages.Add(new() { MessageType = "WebsitePublicationRequested", PayloadJson = JsonSerializer.Serialize(new { jobId = intent.Id }),
            OccurredAtUtc = now, AvailableAtUtc = now });
        Event(intent, job, "WEBSITE_PUBLICATION_QUEUED", now);
        return View(intent, false);
    }

    public Task<WebsitePublicationLease> StartAsync(TerminalActor actor, Guid id, long version, Func<CancellationToken, Task> authorize, CancellationToken token) =>
        StartWithoutTls(actor, id, version, false, authorize, token);

    public Task<WebsitePublicationLease> StartConfirmedAsync(TerminalActor actor, Guid id, long version, Func<CancellationToken, Task> authorize, CancellationToken token) =>
        StartWithoutTls(actor, id, version, true, authorize, token);

    private async Task<WebsitePublicationLease> StartWithoutTls(TerminalActor actor, Guid id, long version, bool confirmed,
        Func<CancellationToken, Task> authorize, CancellationToken token)
    {
        var started = await Start(actor, id, version, confirmed, authorize, null, token);
        return ((WebsitePublicationStart.Started)started).Lease;
    }

    private Task<WebsitePublicationStart> Start(TerminalActor actor, Guid id, long version, bool confirmed,
        Func<CancellationToken, Task> authorize, WebsitePublicationPolicy? policy, CancellationToken token)
    {
        WebsitePublicationIntent? selected = null;
        return Transaction(async () =>
        {
            selected = null;
            return await Begin();
        }, authorize, token, async ct =>
        {
            if (selected is not null) await RequireCurrentPublicationMaterial(selected, ct);
        });

        async Task<WebsitePublicationStart> Begin()
        {
            var intent = await Owned(actor, id, token); Validate(intent);
            var approval = confirmed ? await RequireRegistered(intent, token) : null;
            var job = await db.OperationJobs.SingleAsync(row => row.Id == id, token);
            if (intent.State != "Queued" || intent.Version != version || job.State != "Queued" || job.CancelRequestedAtUtc is not null) throw Unavailable();
            RequireRoutingSupport(intent, policy);
            if (RequiresTls(intent))
            {
                if (!confirmed || policy?.SupportsTls != true) throw new InvalidOperationException("WEBSITE_HTTPS_PUBLICATION_UNAVAILABLE");
                RequireRuntimePolicy(intent, policy);
                try { await RequireCurrentPublicationMaterial(intent, token); }
                catch (InvalidOperationException error) when (error.Message == "WEBSITE_CERTIFICATE_REVOKED")
                {
                    // No lease or host call exists yet. Settle under the same locks as the certificate check.
                    return new WebsitePublicationStart.Cancelled(await CancelLocked(intent, job, error.Message, token));
                }
                selected = intent;
            }
            var host = await Host(intent, token); var now = Now();
            if (now < intent.CreatedAtUtc) throw new InvalidOperationException("WEBSITE_PUBLICATION_CLOCK_INVALID");
            intent.LeaseToken = Guid.NewGuid(); intent.LeaseExpiresAtUtc = now.AddSeconds(90); intent.RootStartedAtUtc = now;
            intent.State = "Executing"; intent.Version++;
            job.State = "Running"; job.Phase = "ApplyingWebsitePublication"; job.StartedAtUtc = now; job.AgentOperationId = id; job.Version++;
            Event(intent, job, "WEBSITE_PUBLICATION_EXECUTING", now);
            _ = host;
            return new WebsitePublicationStart.Started(new(intent, intent.LeaseToken.Value, approval?.DraftVersion));
        }
    }

    public Task<WebsitePublicationLease> ReadConfirmedExecutionAsync(TerminalActor actor, Guid id,
        Func<CancellationToken, Task> authorize, CancellationToken token) => Transaction(async () =>
        {
            var intent = await Owned(actor, id, token); Validate(intent);
            var approval = await RequireRegistered(intent, token);
            if (intent.State is not ("Executing" or "Unknown") || intent.LeaseToken is null || intent.LeaseToken == Guid.Empty ||
                intent.RootStartedAtUtc is null) throw Unavailable();
            _ = await Host(intent, token);
            return new WebsitePublicationLease(intent, intent.LeaseToken.Value, approval.DraftVersion);
        }, authorize, token);

    private async Task<WebsitePublicationApproval> RequireRegistered(WebsitePublicationIntent intent, CancellationToken token)
    {
        var row = await db.WebsitePublicationPlans.AsNoTracking().SingleOrDefaultAsync(plan => plan.Id == intent.Id, token);
        if (row is null || row.State != "Registered" || row.SettledAtUtc is null || row.SettledAtUtc < row.CreatedAtUtc ||
            row.SettledAtUtc >= row.ExpiresAtUtc || row.RequestSha256 != intent.RequestSha256 ||
            row.ActorSubject != intent.ActorSubject || row.LoginBinding != intent.LoginBinding)
            throw new InvalidOperationException("WEBSITE_PUBLICATION_REGISTERED_CONFIRMATION_REQUIRED");
        var approval = WebsitePublicationApproval.Read(row);
        var runtime = WebsiteRuntimeBinding.Create(intent.HostResourceId, intent.ContentRootId, intent.RuntimeInstanceId,
            intent.TopologySha256, WebsitePublicationData.Allocation(intent));
        var actor = new TerminalActor(intent.ActorSubject, null, [], intent.LoginBinding, intent.TraceId, null);
        var command = approval.Command(actor);
        if (command.RequestSha256 != intent.RequestSha256 ||
            WebsitePublicationApproval.From(command, intent).Serialize() != approval.Serialize() ||
            runtime.HostResourceId != command.Runtime.HostResourceId || runtime.ContentRootId != command.Runtime.ContentRootId ||
            runtime.InstanceId != command.Runtime.InstanceId || runtime.TopologySha256 != command.Runtime.TopologySha256 ||
            !runtime.Allocation.SequenceEqual(command.Runtime.Allocation)) throw WebsitePublicationData.Invalid();
        return approval;
    }

    public Task<WebsitePublicationView> FinishAsync(TerminalActor actor, Guid id, Guid leaseToken, WebsitePublicationReceipt receipt,
        Func<CancellationToken, Task> authorize, CancellationToken token) => Transaction(async () =>
        {
            ArgumentNullException.ThrowIfNull(receipt);
            var intent = await Owned(actor, id, token); Validate(intent);
            WebsitePublicationData.RequireReceipt(intent, receipt);
            if (leaseToken == Guid.Empty || intent.LeaseToken != leaseToken) throw Unavailable();
            var json = JsonSerializer.Serialize(receipt, WebsitePublicationData.Json); var hash = WebsiteDraftWrite.Hash(json);
            if (intent.State is "Applied" or "Restored")
            {
                if (intent.EvidenceSha256 != hash) throw Unavailable();
                return View(intent, true);
            }
            if (intent.State is not ("Executing" or "Unknown")) throw Unavailable();
            if (intent.State == "Unknown" && receipt.Outcome == "Unknown" && intent.EvidenceSha256 == hash) return View(intent, true);
            var host = await Host(intent, token); var now = Now();
            if (now < intent.RootStartedAtUtc) throw new InvalidOperationException("WEBSITE_PUBLICATION_CLOCK_INVALID");
            var job = await db.OperationJobs.SingleAsync(row => row.Id == id, token);
            if (receipt.Outcome == "Applied")
            {
                var current = await db.WebsitePublishedSites.SingleOrDefaultAsync(row => row.SiteId == intent.SiteId, token);
                if ((current?.Version ?? 0) != intent.ExpectedPublishedVersion) throw Unavailable();
                if (current is null)
                {
                    current = new WebsitePublishedSite { SiteId = intent.SiteId };
                    db.WebsitePublishedSites.Add(current);
                }
                // A new publication may reorder listeners or change domains. Never carry an opt-in across versions.
                await db.Set<WebsiteAvailabilityMonitor>().Where(r => r.SiteId == intent.SiteId).ExecuteDeleteAsync(token);
                current.DraftRevisionId = intent.DraftRevisionId; current.LastIntentId = intent.Id;
                current.IsActive = intent.Action == "Publish"; current.Version++;
                current.HostPublishedVersion = ++host.PublishedVersion; current.UpdatedAtUtc = now;
                host.Generation = intent.TargetGeneration;
            }
            intent.State = receipt.Outcome; intent.EvidenceJson = json; intent.EvidenceSha256 = hash; intent.Version++;
            intent.ResultCode = "WEBSITE_PUBLICATION_" + receipt.Outcome.ToUpperInvariant();
            job.State = receipt.Outcome == "Applied" ? "Succeeded" : receipt.Outcome == "Restored" ? "Failed" : "Unknown";
            job.Phase = receipt.Outcome == "Unknown" ? "AwaitingWebsiteReconciliation" : "Completed";
            job.ErrorCode = receipt.Outcome == "Applied" ? null : intent.ResultCode;
            job.ResultJson = JsonSerializer.Serialize(new { operationId = id, siteId = intent.SiteId, outcome = receipt.Outcome }); job.Version++;
            if (receipt.Outcome != "Unknown")
            {
                host.ActiveIntentId = null; intent.CompletedAtUtc = now; job.CompletedAtUtc = now;
                await CompleteOutbox(id, now, token);
            }
            host.Version++;
            Event(intent, job, intent.ResultCode, now);
            return View(intent, false);
        }, authorize, token);

    public Task<WebsitePublicationView> CancelQueuedAsync(TerminalActor actor, Guid id, long version, Func<CancellationToken, Task> authorize, CancellationToken token) =>
        Transaction(async () =>
        {
            var intent = await Owned(actor, id, token); Validate(intent);
            if (intent.State == "Cancelled") return View(intent, true);
            if (intent.State != "Queued" || intent.Version != version) throw new InvalidOperationException("WEBSITE_PUBLICATION_ALREADY_STARTED");
            var job = await db.OperationJobs.SingleAsync(row => row.Id == id, token);
            return await CancelLocked(intent, job, "WEBSITE_PUBLICATION_CANCELLED", token);
        }, authorize, token);

    private async Task<WebsitePublicationView> CancelLocked(WebsitePublicationIntent intent, OperationJob job,
        string code, CancellationToken token)
    {
        if (intent.State != "Queued" || intent.LeaseToken is not null || intent.RootStartedAtUtc is not null ||
            job.State != "Queued" || job.StartedAtUtc is not null || job.AgentOperationId is not null) throw Unavailable();
        var host = await Host(intent, token); var now = Now();
        if (now < intent.CreatedAtUtc) throw new InvalidOperationException("WEBSITE_PUBLICATION_CLOCK_INVALID");
        intent.State = "Cancelled"; intent.Version++; intent.CompletedAtUtc = now; intent.ResultCode = code;
        host.ActiveIntentId = null; host.Version++;
        job.State = "Cancelled"; job.Phase = "Completed"; job.CancelRequestedAtUtc = now; job.CompletedAtUtc = now; job.Version++;
        Event(intent, job, intent.ResultCode, now); await CompleteOutbox(intent.Id, now, token);
        return View(intent, false);
    }

    public async Task<WebsitePublicationView?> FindOwnedAsync(TerminalActor actor, Guid id, CancellationToken token)
    {
        Actor(actor); var row = await db.WebsitePublicationIntents.AsNoTracking().SingleOrDefaultAsync(row => row.Id == id &&
            row.ActorSubject == actor.Subject && row.LoginBinding == actor.LoginBinding, token);
        if (row is not null) Validate(row);
        return row is null ? null : View(row, false);
    }

    Task<WebsitePublicationSite[]> IWebsiteHomepageSource.PublishedAsync(CancellationToken token) => Published(token);

    internal async Task<WebsitePublicationSite[]> Published(CancellationToken token)
    {
        var rows = await (from site in db.WebsitePublishedSites.AsNoTracking()
            join revision in db.WebsiteDraftRevisions.AsNoTracking() on site.DraftRevisionId equals revision.Id
            where site.IsActive orderby site.SiteId select new { site.SiteId, revision }).Take(513).ToArrayAsync(token);
        var result = rows.Select(row => new WebsitePublicationSite(row.revision.Id,
            WebsiteDraftWrite.ReadSnapshot(row.revision.SnapshotJson, row.revision.SnapshotSha256))).ToArray();
        if (rows.Where((row, index) => row.SiteId != result[index].Draft.SiteId).Any()) throw WebsitePublicationData.Invalid();
        _ = WebsitePublicationData.Serialize(result);
        return result;
    }

    internal async Task<WebsitePublicationSite[]> Reservations(CancellationToken token)
    {
        var live = await Published(token);
        var host = await db.WebsitePublicationHosts.AsNoTracking().SingleAsync(token);
        if (host.ActiveIntentId is null) return live;
        var intent = await db.WebsitePublicationIntents.AsNoTracking().SingleAsync(row => row.Id == host.ActiveIntentId, token);
        Validate(intent);
        return live.Concat(WebsitePublicationData.Read(intent.TargetJson, intent.TargetSha256)).ToArray();
    }

    private async Task<WebsitePublicationIntent> Owned(TerminalActor actor, Guid id, CancellationToken token)
    {
        Actor(actor);
        return await db.WebsitePublicationIntents.SingleOrDefaultAsync(row => row.Id == id && row.ActorSubject == actor.Subject &&
            row.LoginBinding == actor.LoginBinding, token) ?? throw new KeyNotFoundException("WEBSITE_PUBLICATION_NOT_FOUND");
    }
    private async Task<WebsitePublicationHost> Host(WebsitePublicationIntent intent, CancellationToken token)
    {
        var host = await db.WebsitePublicationHosts.SingleAsync(token);
        if (host.ActiveIntentId != intent.Id || host.PublishedVersion != intent.ExpectedHostVersion || host.Generation != intent.PreviousGeneration ||
            host.RuntimeInstanceId != intent.RuntimeInstanceId || host.HostResourceId != intent.HostResourceId || host.ContentRootId != intent.ContentRootId ||
            host.TopologySha256 != intent.TopologySha256) throw Unavailable();
        return host;
    }
    private static void Validate(WebsitePublicationIntent intent)
    {
        var allocation = WebsitePublicationData.Allocation(intent);
        var before = WebsitePublicationData.Read(intent.BeforeJson, intent.BeforeSha256);
        var target = WebsitePublicationData.Read(intent.TargetJson, intent.TargetSha256);
        var previous = WebsitePublicationData.ApprovalPlan(before, allocation, []).Generation;
        if (WebsitePublicationData.ApprovalPlan(target, allocation, []).Generation != intent.TargetGeneration ||
            (intent.ExpectedHostVersion == 0 ? before.Length != 0 || intent.PreviousGeneration != WebsitePublicationData.Bootstrap : previous != intent.PreviousGeneration))
            throw WebsitePublicationData.Invalid();
        if (intent.EvidenceJson is not null)
        {
            if (WebsiteDraftWrite.Hash(intent.EvidenceJson) != intent.EvidenceSha256) throw WebsitePublicationData.Invalid();
            var receipt = JsonSerializer.Deserialize<WebsitePublicationReceipt>(intent.EvidenceJson, WebsitePublicationData.Json) ?? throw WebsitePublicationData.Invalid();
            WebsitePublicationData.RequireReceipt(intent, receipt);
            if (receipt.Outcome != intent.State) throw WebsitePublicationData.Invalid();
        }
    }
    private void Event(WebsitePublicationIntent intent, OperationJob job, string code, DateTimeOffset now)
    {
        db.WebsitePublicationEvents.Add(new() { IntentId = intent.Id, Sequence = intent.Version, State = intent.State,
            MessageCode = code, RequestSha256 = intent.RequestSha256, EvidenceSha256 = intent.EvidenceSha256, CreatedAtUtc = now });
        db.OperationJobEvents.Add(new() { JobId = intent.Id, Sequence = intent.Version + 1, State = job.State, Phase = job.Phase,
            MessageCode = code, OccurredAtUtc = now });
        db.AuditEvents.Add(new() { ActorSubject = intent.ActorSubject, TraceId = intent.TraceId, JobId = intent.Id,
            Action = "websites." + intent.Action.ToLowerInvariant(), TargetType = "Website", TargetId = intent.SiteId.ToString("D"),
            Result = intent.State, DetailJson = JsonSerializer.Serialize(new { requestSha256 = intent.RequestSha256 }) });
    }
    private Task<int> CompleteOutbox(Guid id, DateTimeOffset now, CancellationToken token) => db.Database.ExecuteSqlInterpolatedAsync(
        $"UPDATE outbox_messages SET processed_at_utc={now} WHERE message_type='WebsitePublicationRequested' AND payload_json->>'jobId'={id.ToString("D")}", token);

    private Task<T> Transaction<T>(Func<Task<T>> action, Func<CancellationToken, Task> authorize, CancellationToken token,
        Func<CancellationToken, Task>? beforeCommit = null) =>
        db.Database.CreateExecutionStrategy().ExecuteAsync<T>(_ => TransactionOnce(action, authorize, beforeCommit, token), token);

    private async Task<T> TransactionOnce<T>(Func<Task<T>> action, Func<CancellationToken, Task> authorize,
        Func<CancellationToken, Task>? beforeCommit, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(authorize);
        if (db.ChangeTracker.HasChanges() || db.ChangeTracker.Entries().Any(entry => entry.Entity is WebsitePublicationHost or
            WebsitePublicationIntent or WebsitePublicationPlan or WebsitePublicationDelivery or WebsitePublicationDeliveryRetirement or WebsitePublishedSite or WebsitePublicationEvent or OperationJob))
            throw new InvalidOperationException("WEBSITE_PUBLICATION_CONTEXT_NOT_CLEAN");
        var prior = db.ChangeTracker.Entries().Select(entry => entry.Entity).ToHashSet(ReferenceEqualityComparer.Instance);
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        try
        {
            await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(41307401)", token);
            await authorize(token); token.ThrowIfCancellationRequested();
            var result = await action();
            await db.SaveChangesAsync(token);
            await authorize(token); token.ThrowIfCancellationRequested();
            if (beforeCommit is not null) await beforeCommit(token);
            await transaction.CommitAsync(token);
            return result;
        }
        finally
        {
            foreach (var entry in db.ChangeTracker.Entries().Where(entry => !prior.Contains(entry.Entity)).ToArray())
                entry.State = EntityState.Detached;
        }
    }
    private DateTimeOffset Now() { var ticks = clock.GetUtcNow().UtcTicks; return new(ticks - ticks % TimeSpan.TicksPerMicrosecond, TimeSpan.Zero); }
    private static void Actor(TerminalActor actor) => WebsitePublicationData.Actor(actor);
    private static WebsitePublicationView View(WebsitePublicationIntent row, bool replayed) => new(row.Id, row.SiteId, row.Action,
        row.State, row.Version, row.ExpectedPublishedVersion, row.ExpectedHostVersion, row.ResultCode, replayed);
    private static InvalidOperationException Unavailable() => new("WEBSITE_PUBLICATION_VERSION_OR_STATE_CHANGED");

    private async Task ValidateSelectedTls(string owner, WebsiteDraftSnapshot selected, CancellationToken token)
    {
        if (selected.Tls is null) return;
        var resolved = await new WebsiteDraftRepository(db, clock, certificateProtector).ValidateTlsAsync(owner, selected.Routing,
            WebsiteDraftTls.Change(selected.Tls), token);
        if (resolved?.PublicSha256 != selected.Tls.PublicSha256) throw new InvalidOperationException("WEBSITE_DRAFT_CERTIFICATE_UNAVAILABLE");
    }
}
