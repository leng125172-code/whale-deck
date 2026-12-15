using System.Text.Json.Serialization;
using WhaleDeck.Application.Abstractions;
using WhaleDeck.Application.Models;

namespace WhaleDeck.Application.Sites;

public sealed record WebsiteAvailabilityChange(long PublishedVersion, long Revision, int ListenerIndex, int HostnameIndex, bool Enabled);
public sealed record WebsiteAvailabilityView(Guid SiteId, long PublishedVersion, long Revision, int ListenerIndex,
    int HostnameIndex, string State, int ConsecutiveFailures, string? LastResult, int? LastStatus,
    DateTimeOffset? CheckedAtUtc, DateTimeOffset? DueAtUtc,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? IssueCode = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? PausedAtUtc = null);

public enum WebsiteAvailabilityIssue
{
    AdministratorRequired,
    AuthorizationRequired,
    RuntimeChanged,
    IdentityUnavailable
}
public sealed record WebsiteAvailabilityClaim(Guid SiteId, long PublishedVersion, int ListenerIndex, int HostnameIndex,
    Guid Lease, string Owner);
public sealed record WebsiteAvailabilityApproval(TerminalActor Actor, string InstanceId, string Topology)
{
    public override string ToString() => "Website availability approval [omitted]";
}

public interface IWebsiteAvailabilityStore
{
    Task<WebsiteAvailabilityView> ReadAsync(string owner, Guid id, CancellationToken token);
    Task<WebsiteAvailabilityView> ChangeAsync(TerminalActor actor, WebsiteTrafficScope scope, WebsiteAvailabilityChange change,
        Func<CancellationToken, Task> authorize, CancellationToken token);
    Task<WebsiteAvailabilityClaim?> ClaimAsync(CancellationToken token);
    Task<WebsiteAvailabilityApproval> ApprovalAsync(WebsiteAvailabilityClaim claim, CancellationToken token);
    Task<bool> CurrentAsync(WebsiteAvailabilityClaim claim, CancellationToken token);
    Task FinishAsync(WebsiteAvailabilityClaim claim, WebsiteTrafficScope? scope, string result, int? status, CancellationToken token,
        WebsiteAvailabilityIssue? issue = null);
}

public sealed record WebsiteAvailabilityTransition(string State, int Failures, string? Notice)
{
    public static WebsiteAvailabilityTransition Next(string state, int failures, string? previous, string result, int? status)
    {
        if (result == "Paused") return new("Paused", 0, "WEBSITE_CHECK_PAUSED");
        if (result == "Response" && status is >= 200 and < 300)
            return new("Up", 0, state is "Down" or "Indeterminate" ? "WEBSITE_CHECK_RECOVERED" : null);
        // A failed monitor is not a bad HTTP response. Count the two separately.
        var unknown = result == "CheckFailed";
        var count = (previous == "CheckFailed") == unknown ? Math.Min(failures + 1, 2) : 1;
        if (count < 2) return new(state, count, null);
        var next = unknown ? "Indeterminate" : "Down";
        return new(next, count, state == next ? null : unknown ? "WEBSITE_CHECK_UNAVAILABLE" : "WEBSITE_CHECK_DOWN");
    }
}

public sealed class WebsiteAvailability(WebsiteAuthorization authorization, IPrivilegedIdentityDirectory identity,
    IWebsiteAvailabilityStore store, IWebsiteTrafficReader reader, WebsiteHomepage homepage,
    WebsitePublicationWorkerPolicy settings, TimeProvider clock)
{
    public async Task<WebsiteAvailabilityView> ReadAsync(TerminalActor actor, Guid id, CancellationToken token)
    {
        await authorization.RequireAdministratorAsync(actor, token);
        var view = await store.ReadAsync(actor.Subject, id, token);
        await authorization.RequireAdministratorAsync(actor, token);
        return view;
    }

    public async Task<WebsiteAvailabilityView> ChangeAsync(TerminalActor actor, Guid id, WebsiteAvailabilityChange change,
        CancellationToken token)
    {
        Task Check(CancellationToken ct) => authorization.RequireAdministratorAsync(actor, ct);
        await Check(token);
        if (change.Revision is < 0 or long.MaxValue || change.PublishedVersion is < 1 or long.MaxValue ||
            change.ListenerIndex is < 0 or >= 16 || change.HostnameIndex is < 0 or >= 32 || id == Guid.Empty)
            throw new ArgumentException("WEBSITE_HOMEPAGE_INVALID");
        var scope = await reader.FindAsync(actor.Subject, id, token) ?? throw new KeyNotFoundException("WEBSITE_NOT_FOUND");
        if (scope.PublishedVersion != change.PublishedVersion) throw Changed();
        if (change.Enabled)
        {
            if (!settings.Enabled) throw new InvalidOperationException("WEBSITE_CENTER_DISABLED");
            await homepage.TargetAsync(id, change.ListenerIndex, change.HostnameIndex, token);
        }
        return await store.ChangeAsync(actor, scope, change, Check, token);
    }

    public async Task<bool> ProcessNextAsync(CancellationToken stopping)
    {
        if (!settings.Enabled || await store.ClaimAsync(stopping) is not { } claim) return false;
        WebsiteTrafficScope? scope = null;
        var result = "CheckFailed";
        int? status = null;
        WebsiteAvailabilityIssue? issue = null;
        try
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stopping);
            deadline.CancelAfter(TimeSpan.FromSeconds(45));
            var token = deadline.Token;
            var approval = await store.ApprovalAsync(claim, token);
            // An encrypted opt-in authorizes only this read. No browser session is reopened.
            async Task Current(CancellationToken ct)
            {
                var user = await identity.ResolveForPrivilegedActionAsync(claim.Owner, approval.Actor.Name, ct);
                if (user.Subject != claim.Owner || !user.IsAdministrator || user.PermissionExpiresAtUtc <= clock.GetUtcNow())
                {
                    issue = WebsiteAvailabilityIssue.AdministratorRequired;
                    throw new UnauthorizedAccessException();
                }
                if (!await store.CurrentAsync(claim, ct)) throw Changed();
            }
            await Current(token);
            scope = await reader.FindAsync(claim.Owner, claim.SiteId, token);
            if (scope is null || scope.PublishedVersion != claim.PublishedVersion) throw Changed();
            if (scope.InstanceId != approval.InstanceId || scope.Topology != approval.Topology)
            {
                issue = WebsiteAvailabilityIssue.RuntimeChanged;
                throw new UnauthorizedAccessException();
            }
            var report = await homepage.ObserveAsync(approval.Actor, scope, claim.ListenerIndex, claim.HostnameIndex, Current, token);
            result = report.Observation.Result;
            status = report.Observation.Status;
        }
        catch (UnauthorizedAccessException error) when (error.InnerException is IdentityDirectoryUnavailableException)
        {
            // No request is allowed without a fresh decision. Keep the schedule for the next check.
            issue = WebsiteAvailabilityIssue.IdentityUnavailable;
            result = "CheckFailed";
        }
        catch (UnauthorizedAccessException)
        {
            issue ??= WebsiteAvailabilityIssue.AuthorizationRequired;
            result = "Paused";
        }
        catch (Exception) when (!stopping.IsCancellationRequested)
        {
            // Transport, policy source or directory unavailable. Never classify this as an HTTP failure.
        }
        stopping.ThrowIfCancellationRequested();
        await store.FinishAsync(claim, scope, result, status, stopping, issue);
        return true;
    }

    private static InvalidOperationException Changed() => new("WEBSITE_PUBLICATION_CHANGED");
}
