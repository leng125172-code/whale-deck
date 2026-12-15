using System.Data;
using Microsoft.EntityFrameworkCore;
using WhaleDeck.Application.Sites;
using WhaleDeck.Domain.Entities;

namespace WhaleDeck.Infrastructure.Persistence;

/// <summary>Unpublished-site persistence only. No filesystem, network listener or deployment RPC is invoked.</summary>
public sealed partial class WebsiteDraftRepository(PlatformDbContext db, TimeProvider clock,
    IWebsiteCertificateKeyProtector? certificateProtector = null) : IWebsiteDraftRepository
{
    public Task<WebsiteDraftWriteResult> WriteAsync(WebsiteDraftWrite command,
        IReadOnlyList<SiteListener> protectedListeners, Func<CancellationToken, Task> revalidateAuthorization,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command); ArgumentNullException.ThrowIfNull(protectedListeners);
        ArgumentNullException.ThrowIfNull(revalidateAuthorization);
        var reserved = protectedListeners.Take(129).ToArray();
        _ = StaticSiteConfiguration.Create([], reserved);
        return db.Database.CreateExecutionStrategy().ExecuteAsync<WebsiteDraftWriteResult>(
            _ => WriteOnceAsync(command, reserved, revalidateAuthorization, cancellationToken), cancellationToken);
    }

    private async Task<WebsiteDraftWriteResult> WriteOnceAsync(WebsiteDraftWrite command,
        IReadOnlyList<SiteListener> protectedListeners, Func<CancellationToken, Task> revalidateAuthorization,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(protectedListeners);
        ArgumentNullException.ThrowIfNull(revalidateAuthorization);
        // Own only this unit of work: do not accidentally commit changes staged by another service.
        if (db.ChangeTracker.HasChanges()) throw new InvalidOperationException("WEBSITE_DRAFT_CONTEXT_NOT_CLEAN");
        var callerEntries = db.ChangeTracker.Entries().Select(entry => entry.Entity).ToHashSet(ReferenceEqualityComparer.Instance);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        try
        {
            await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(41307401)", cancellationToken);
            await revalidateAuthorization(cancellationToken);
            var prior = await db.WebsiteDraftRevisions.AsNoTracking().SingleOrDefaultAsync(row =>
                row.ActorSubject == command.ActorSubject && row.IdempotencyKey == command.IdempotencyKey, cancellationToken);
            if (prior is not null)
            {
                if (prior.RequestSha256 != command.RequestSha256 || prior.LoginBinding != command.LoginBinding)
                    throw new InvalidOperationException("WEBSITE_DRAFT_IDEMPOTENCY_CONFLICT");
                var original = WebsiteDraftWrite.ReadSnapshot(prior.SnapshotJson, prior.SnapshotSha256);
                await revalidateAuthorization(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                return new(original, prior.Id, true);
            }
            var state = await db.WebsiteCatalogStates.AsNoTracking().SingleAsync(row => row.Id == 1, cancellationToken);
            if (state.Revision == long.MaxValue) throw new InvalidOperationException("WEBSITE_DRAFT_CATALOG_EXHAUSTED");
            var existing = await db.WebsiteDrafts.AsNoTracking().SingleOrDefaultAsync(row => row.Id == command.Routing.Id, cancellationToken);
            if (command.Action == "Create")
            {
                if (existing is not null || await db.ManagedResources.AnyAsync(row => row.Id == command.Routing.Id, cancellationToken))
                    throw Unavailable();
            }
            else if (existing is null || existing.OwnerSubject != command.ActorSubject || existing.State != "Draft" ||
                     existing.Version != command.ExpectedVersion || existing.ContentRootId != command.ContentRootId)
                throw Unavailable();

            var publication = new WebsitePublicationRepository(db, clock);
            if (command.Action == "DeleteDraft" && (await db.WebsitePublishedSites.AnyAsync(row => row.SiteId == command.Routing.Id && row.IsActive, cancellationToken) ||
                await db.WebsitePublicationIntents.AnyAsync(row => row.SiteId == command.Routing.Id && row.CompletedAtUtc == null, cancellationToken)))
                throw new InvalidOperationException("WEBSITE_DRAFT_PUBLICATION_STILL_ACTIVE");
            WebsitePublicationData.Reservations(command.Routing, await publication.Reservations(cancellationToken), protectedListeners);
            var active = await db.WebsiteDrafts.AsNoTracking().Where(row => row.State == "Draft")
                .OrderBy(row => row.Id).Take(513).ToArrayAsync(cancellationToken);
            var snapshots = await Snapshots(active, cancellationToken);
            if (command.Action == "Replace" && command.Routing.HttpsRedirect is null &&
                snapshots.Single(row => row.SiteId == command.Routing.Id).Routing.HttpsRedirect is { StatusCode: not 0 })
                throw new InvalidOperationException("WEBSITE_HTTPS_REDIRECT_REQUIRED");
            // Older clients omit the field. Removing active limits requires an explicit pair of zeroes.
            if (command.Action == "Replace" && command.Routing.TransferLimits is null &&
                snapshots.Single(row => row.SiteId == command.Routing.Id).Routing.TransferLimits is
                    { MaxConcurrentRequests: > 0 } or { DownloadKiBPerSecond: > 0 })
                throw new InvalidOperationException("WEBSITE_TRANSFER_LIMITS_REQUIRED");
            var definitions = snapshots.Where(row => row.SiteId != command.Routing.Id).Select(row => row.Routing).ToList();
            if (command.Action != "DeleteDraft") definitions.Add(command.Routing);
            _ = StaticSiteConfiguration.Create(definitions, protectedListeners);
            if (command.Action == "DeleteDraft")
            {
                var previous = snapshots.Single(row => row.SiteId == command.Routing.Id);
                if (previous.DisplayName != command.DisplayName || previous.Routing.AllowHttp01 != command.Routing.AllowHttp01 ||
                    previous.Routing.HttpsRedirect != command.Routing.HttpsRedirect ||
                    previous.Routing.TransferLimits != command.Routing.TransferLimits ||
                    StaticSiteNginxConfiguration.Render(StaticSiteConfiguration.Create([previous.Routing], [])) !=
                    StaticSiteNginxConfiguration.Render(StaticSiteConfiguration.Create([command.Routing], [])) ||
                    System.Text.Json.JsonSerializer.Serialize(WebsiteDraftTls.Change(previous.Tls)) !=
                    System.Text.Json.JsonSerializer.Serialize(command.Tls)) throw Unavailable();
            }
            var tls = command.Action == "DeleteDraft" ? snapshots.Single(row => row.SiteId == command.Routing.Id).Tls :
                await ResolveTls(command, cancellationToken);
            var now = Now();
            if (existing is not null && now < existing.UpdatedAtUtc) throw new InvalidOperationException("WEBSITE_DRAFT_CLOCK_INVALID");
            var version = command.ExpectedVersion + 1;
            var catalogRevision = state.Revision + 1;
            var resultState = command.Action == "DeleteDraft" ? "DeletedDraft" : "Draft";
            var snapshot = new WebsiteDraftSnapshot(command.Routing.Id, command.DisplayName, command.ContentRootId,
                command.Routing, version, catalogRevision, resultState, existing?.CreatedAtUtc ?? now, now, tls);
            if (existing is null)
            {
                db.ManagedResources.Add(new ManagedResource { Id = snapshot.SiteId, ResourceType = "Website",
                    ExternalId = "site:" + snapshot.SiteId.ToString("N"), DisplayName = snapshot.DisplayName,
                    ProtectionLevel = "Managed", Source = "WebsiteDraft", LastSeenAtUtc = now, Version = version });
                db.WebsiteDrafts.Add(new WebsiteDraftRecord { Id = snapshot.SiteId, OwnerSubject = command.ActorSubject,
                    ContentRootId = snapshot.ContentRootId, DisplayName = snapshot.DisplayName, IsDefault = snapshot.Routing.IsDefault,
                    State = resultState, Version = version, CatalogRevision = catalogRevision, CreatedAtUtc = now, UpdatedAtUtc = now,
                    CertificateId = tls?.CertificateId, CertificateVersion = tls?.CertificateVersion, CertificatePublicSha256 = tls?.PublicSha256 });
            }
            else
            {
                var changed = await db.WebsiteDrafts.Where(row => row.Id == snapshot.SiteId && row.Version == command.ExpectedVersion &&
                    row.OwnerSubject == command.ActorSubject && row.State == "Draft").ExecuteUpdateAsync(setters => setters
                    .SetProperty(row => row.DisplayName, snapshot.DisplayName).SetProperty(row => row.IsDefault, snapshot.Routing.IsDefault)
                    .SetProperty(row => row.State, resultState).SetProperty(row => row.Version, version)
                    .SetProperty(row => row.CertificateId, tls == null ? null : (Guid?)tls.CertificateId)
                    .SetProperty(row => row.CertificateVersion, tls == null ? null : (long?)tls.CertificateVersion)
                    .SetProperty(row => row.CertificatePublicSha256, tls == null ? null : tls.PublicSha256)
                    .SetProperty(row => row.CatalogRevision, catalogRevision).SetProperty(row => row.UpdatedAtUtc, now)
                    .SetProperty(row => row.DeletedAtUtc, resultState == "DeletedDraft" ? (DateTimeOffset?)now : null), cancellationToken);
                if (changed != 1) throw Unavailable();
                changed = await db.ManagedResources.Where(row => row.Id == snapshot.SiteId && row.ResourceType == "Website" &&
                    row.Source == "WebsiteDraft" && row.ProtectionLevel == "Managed").ExecuteUpdateAsync(setters => setters
                    .SetProperty(row => row.DisplayName, snapshot.DisplayName).SetProperty(row => row.Version, row => row.Version + 1)
                    .SetProperty(row => row.LastSeenAtUtc, now), cancellationToken);
                if (changed != 1) throw Unavailable();
                if (command.Action != "DeleteDraft")
                {
                    await db.WebsiteDraftHostnames.Where(row => row.SiteId == snapshot.SiteId).ExecuteDeleteAsync(cancellationToken);
                    await db.WebsiteDraftListeners.Where(row => row.SiteId == snapshot.SiteId).ExecuteDeleteAsync(cancellationToken);
                }
            }
            if (command.Action != "DeleteDraft")
            {
                db.WebsiteDraftListeners.AddRange(command.Routing.Listeners.Select(listener => new WebsiteDraftListener
                    { SiteId = snapshot.SiteId, Address = listener.Address, Port = listener.Port, UsesTls = tls != null && tls.Listeners.Contains(listener) }));
                db.WebsiteDraftHostnames.AddRange(command.Routing.Hostnames.Select(name => new WebsiteDraftHostname { SiteId = snapshot.SiteId, Name = name }));
            }
            var json = WebsiteDraftWrite.SerializeSnapshot(snapshot);
            var revision = new WebsiteDraftRevision { Id = Guid.NewGuid(), SiteId = snapshot.SiteId,
                IdempotencyKey = command.IdempotencyKey, ActorSubject = command.ActorSubject, LoginBinding = command.LoginBinding,
                TraceId = command.TraceId, Action = command.Action, PreviousVersion = command.ExpectedVersion,
                SiteVersion = version, CatalogRevision = catalogRevision, RequestSha256 = command.RequestSha256,
                SnapshotJson = json, SnapshotSha256 = WebsiteDraftWrite.Hash(json), CreatedAtUtc = now };
            db.WebsiteDraftRevisions.Add(revision);
            var epochChanged = await db.WebsiteCatalogStates.Where(row => row.Id == 1 && row.Revision == state.Revision)
                .ExecuteUpdateAsync(setters => setters.SetProperty(row => row.Revision, catalogRevision), cancellationToken);
            if (epochChanged != 1) throw Unavailable();
            await db.SaveChangesAsync(cancellationToken);
            await revalidateAuthorization(cancellationToken);
            if (command.Action != "DeleteDraft" && tls is not null) _ = await ResolveTls(command, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return new(snapshot, revision.Id, false);
        }
        finally
        {
            // Release only our entity entries, including failed additions; caller-owned tracked objects remain intact.
            foreach (var entry in db.ChangeTracker.Entries().Where(entry => !callerEntries.Contains(entry.Entity) &&
                         (entry.Entity is WebsiteDraftRecord or WebsiteDraftListener or WebsiteDraftHostname or WebsiteDraftRevision ||
                          entry.Entity is ManagedResource resource && resource.Source == "WebsiteDraft")).ToArray())
                entry.State = EntityState.Detached;
        }
    }

    public async Task<WebsiteDraftSnapshot?> FindOwnedAsync(string subject, Guid siteId, CancellationToken cancellationToken)
    {
        Subject(subject);
        return await db.Database.CreateExecutionStrategy().ExecuteAsync<WebsiteDraftSnapshot?>(async _ =>
        {
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, cancellationToken);
            var row = await db.WebsiteDrafts.AsNoTracking().SingleOrDefaultAsync(row => row.Id == siteId && row.OwnerSubject == subject, cancellationToken);
            var result = row is null ? null : (await Snapshots([row], cancellationToken))[0];
            await transaction.CommitAsync(cancellationToken);
            return result;
        }, cancellationToken);
    }

    public async Task<IReadOnlyList<WebsiteDraftSnapshot>> ListOwnedAsync(string subject, int take, CancellationToken cancellationToken)
    {
        Subject(subject);
        if (take is < 1 or > 100) throw new ArgumentException("WEBSITE_DRAFT_PAGE_INVALID");
        return await db.Database.CreateExecutionStrategy().ExecuteAsync<IReadOnlyList<WebsiteDraftSnapshot>>(async _ =>
        {
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, cancellationToken);
            var rows = await db.WebsiteDrafts.AsNoTracking().Where(row => row.OwnerSubject == subject && row.State == "Draft")
                .OrderBy(row => row.CreatedAtUtc).ThenBy(row => row.Id).Take(take).ToArrayAsync(cancellationToken);
            var result = await Snapshots(rows, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return result;
        }, cancellationToken);
    }

    public async Task<WebsiteDraftSaveReceipt?> FindSaveAsync(string subject, string loginBinding, Guid siteId,
        Guid key, CancellationToken cancellationToken)
    {
        Subject(subject);
        if (!WhaleDeck.Application.Services.BffSessionValidation.ValidBinding(loginBinding) ||
            siteId == Guid.Empty || key == Guid.Empty) throw new ArgumentException("WEBSITE_DRAFT_INPUT_INVALID");
        var row = await db.WebsiteDraftRevisions.AsNoTracking().SingleOrDefaultAsync(revision =>
            revision.ActorSubject == subject && revision.IdempotencyKey == key && revision.SiteId == siteId &&
            revision.LoginBinding == loginBinding && (revision.Action == "Create" || revision.Action == "Replace"),
            cancellationToken);
        if (row is null) return null;
        var snapshot = WebsiteDraftWrite.ReadSnapshot(row.SnapshotJson, row.SnapshotSha256);
        if (snapshot.State != "Draft" || snapshot.SiteId != siteId || snapshot.Version != row.SiteVersion ||
            snapshot.CatalogRevision != row.CatalogRevision || row.SiteVersion < 1 || row.PreviousVersion != row.SiteVersion - 1 ||
            (row.Action == "Create") != (row.SiteVersion == 1) || row.Id == Guid.Empty)
            throw new InvalidOperationException("WEBSITE_DRAFT_CATALOG_INCONSISTENT");
        return new(siteId, row.Id, row.SiteVersion);
    }

    public async Task<WebsiteDraftSnapshot?> FindRevisionOwnedAsync(string subject, Guid siteId, long version, CancellationToken cancellationToken)
    {
        Subject(subject);
        if (version < 1) throw new ArgumentException("WEBSITE_DRAFT_VERSION_INVALID");
        var revision = await db.WebsiteDraftRevisions.AsNoTracking().SingleOrDefaultAsync(row => row.ActorSubject == subject &&
            row.SiteId == siteId && row.SiteVersion == version, cancellationToken);
        return revision is null ? null : WebsiteDraftWrite.ReadSnapshot(revision.SnapshotJson, revision.SnapshotSha256);
    }

    internal async Task<WebsiteDraftSnapshot[]> Snapshots(IReadOnlyCollection<WebsiteDraftRecord> rows, CancellationToken token)
    {
        var ids = rows.Select(row => row.Id).ToArray();
        var listeners = await db.WebsiteDraftListeners.AsNoTracking().Where(row => ids.Contains(row.SiteId)).ToArrayAsync(token);
        var names = await db.WebsiteDraftHostnames.AsNoTracking().Where(row => ids.Contains(row.SiteId)).ToArrayAsync(token);
        var revisions = await (from revision in db.WebsiteDraftRevisions.AsNoTracking()
            join draft in db.WebsiteDrafts.AsNoTracking() on revision.SiteId equals draft.Id
            where ids.Contains(draft.Id) && revision.SiteVersion == draft.Version
            select new { revision.SiteId, revision.SnapshotSha256, revision.SnapshotJson }).ToDictionaryAsync(row => row.SiteId, token);
        return rows.Select(row =>
        {
            if (!revisions.TryGetValue(row.Id, out var revision))
                throw new InvalidOperationException("WEBSITE_DRAFT_CATALOG_INCONSISTENT");
            var saved = WebsiteDraftWrite.ReadSnapshot(revision.SnapshotJson, revision.SnapshotSha256).Routing;
            var routing = new StaticSiteDefinition(row.Id, listeners.Where(item => item.SiteId == row.Id)
                .OrderBy(item => item.Address, StringComparer.Ordinal).ThenBy(item => item.Port)
                .Select(item => new SiteListener(item.Address, item.Port)).ToArray(),
                names.Where(item => item.SiteId == row.Id).Select(item => item.Name).Order(StringComparer.Ordinal).ToArray(), row.IsDefault)
            {
                AllowHttp01 = saved.AllowHttp01,
                TransferLimits = saved.TransferLimits,
                HttpsRedirect = saved.HttpsRedirect
            };
            routing = StaticSiteConfiguration.Create([routing], []).Sites[0];
            var snapshot = new WebsiteDraftSnapshot(row.Id, row.DisplayName, row.ContentRootId, routing, row.Version,
                row.CatalogRevision, row.State, row.CreatedAtUtc, row.UpdatedAtUtc, ReadTls(row, listeners, routing));
            if (revision.SnapshotSha256 != WebsiteDraftWrite.Hash(WebsiteDraftWrite.SerializeSnapshot(snapshot)))
                throw new InvalidOperationException("WEBSITE_DRAFT_CATALOG_INCONSISTENT");
            return snapshot;
        }).ToArray();
    }

    private DateTimeOffset Now()
    {
        var ticks = clock.GetUtcNow().UtcTicks;
        return new(ticks - ticks % TimeSpan.TicksPerMicrosecond, TimeSpan.Zero);
    }

    private static void Subject(string subject)
    {
        if (string.IsNullOrWhiteSpace(subject) || subject.Length > 256 || subject != subject.Trim() || subject.Any(char.IsControl))
            throw new ArgumentException("WEBSITE_DRAFT_SUBJECT_INVALID");
    }
    private static InvalidOperationException Unavailable() => new("WEBSITE_DRAFT_UNAVAILABLE_OR_VERSION_CHANGED");
}
