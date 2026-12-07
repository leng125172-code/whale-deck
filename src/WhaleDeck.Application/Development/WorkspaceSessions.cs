using System.Security.Cryptography;
using System.Text.Json;
using WhaleDeck.Application.Models;
using WhaleDeck.Application.Services;
using WhaleDeck.Domain.Entities;

namespace WhaleDeck.Application.Development;

/// <summary>A target selected and verified by the control plane, outside the browser transport.</summary>
public sealed record WorkspaceSessionTarget(Guid WorkspaceId, string Kind, string Name, Guid InstanceId, Guid? RunId, string Origin);
public sealed record WorkspaceSessionGrant(Guid SessionId, string Ticket, DateTimeOffset ClaimBeforeUtc, DateTimeOffset ExpiresAtUtc)
{
    public override string ToString() => $"Workspace session grant {SessionId:D}";
}
public sealed record WorkspaceSessionLease(Guid SessionId, DateTimeOffset LeaseUntilUtc, DateTimeOffset ExpiresAtUtc);

public interface IWorkspaceSessionStore
{
    Task IssueAsync(TerminalActor actor, WorkspaceDefinition workspace, WorkspaceSessionRecord candidate, CancellationToken token);
    Task<WorkspaceSessionLease> ClaimAsync(TerminalActor actor, WorkspaceDefinition workspace, WorkspaceSessionTarget target,
        Guid sessionId, string claimSha256, CancellationToken token);
    Task<WorkspaceSessionLease?> RenewAsync(TerminalActor actor, WorkspaceDefinition workspace, WorkspaceSessionTarget target,
        Guid sessionId, CancellationToken token);
    Task CloseAsync(TerminalActor actor, Guid workspaceId, Guid sessionId, string code, CancellationToken token);
}

public sealed class WorkspaceSessions(WorkspaceRuns access, IWorkspaceSessionStore store, TimeProvider clock)
{
    public const string DesktopTargetName = "desktop-ide";
    public const string Revoked = "WORKSPACE_SESSION_REVOKED";
    public const string Closed = "WORKSPACE_SESSION_CLOSED";
    public const string Disconnected = "WORKSPACE_SESSION_DISCONNECTED";

    public async Task<WorkspaceSessionGrant> IssueAsync(TerminalActor actor, WorkspaceSessionTarget target, CancellationToken token)
    {
        FileManagementService.ValidateActor(actor);
        ValidateTarget(target);
        var workspace = await access.RequireAsync(actor, target.WorkspaceId, token);
        var now = clock.GetUtcNow();
        var ticket = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        var id = Guid.NewGuid();
        var candidate = new WorkspaceSessionRecord
        {
            Id = id, WorkspaceId = workspace.Id, RunId = target.RunId, InstanceId = target.InstanceId,
            TargetName = target.Name, Kind = target.Kind, Origin = target.Origin, ActorSubject = actor.Subject,
            LoginBinding = actor.LoginBinding, GrantSha256 = Digest(ticket, id, actor, workspace, target),
            EnvironmentSha256 = workspace.EnvironmentSha256, WorkspaceVersion = workspace.Version, LifecycleVersion = workspace.LifecycleVersion,
            CreatedAtUtc = now, GrantExpiresAtUtc = now.AddSeconds(30), ExpiresAtUtc = now.AddMinutes(10)
        };
        await store.IssueAsync(actor, workspace, candidate, token);
        return new(id, ticket, candidate.GrantExpiresAtUtc, candidate.ExpiresAtUtc);
    }

    public async Task<WorkspaceSessionLease> ClaimAsync(TerminalActor actor, WorkspaceSessionTarget target,
        string requestOrigin, Guid sessionId, string ticket, CancellationToken token)
    {
        FileManagementService.ValidateActor(actor);
        ValidateTarget(target);
        RequireOrigin(target, requestOrigin);
        if (sessionId == Guid.Empty || !WorkspaceSources.Digest(ticket))
            throw new ArgumentException("WORKSPACE_SESSION_TICKET_INVALID");
        var workspace = await access.RequireAsync(actor, target.WorkspaceId, token);
        return await store.ClaimAsync(actor, workspace, target, sessionId, Digest(ticket, sessionId, actor, workspace, target), token);
    }

    public async Task<WorkspaceSessionLease?> RenewAsync(TerminalActor actor, WorkspaceSessionTarget target,
        string requestOrigin, Guid sessionId, CancellationToken token)
    {
        FileManagementService.ValidateActor(actor);
        ValidateTarget(target);
        RequireOrigin(target, requestOrigin);
        var workspace = await access.RequireAsync(actor, target.WorkspaceId, token);
        return await store.RenewAsync(actor, workspace, target, sessionId, token);
    }

    // The original authenticated login can clean up its own stale connection.
    public Task CloseAsync(TerminalActor actor, Guid workspaceId, Guid sessionId, string code, CancellationToken token)
    {
        FileManagementService.ValidateActor(actor);
        if (workspaceId == Guid.Empty || sessionId == Guid.Empty || code is not (Closed or Disconnected or Revoked))
            throw new ArgumentException("WORKSPACE_SESSION_CLOSE_INVALID");
        return store.CloseAsync(actor, workspaceId, sessionId, code, token);
    }

    private static void RequireOrigin(WorkspaceSessionTarget target, string origin)
    {
        if (target.Origin != origin) throw new UnauthorizedAccessException("WORKSPACE_SESSION_ORIGIN_MISMATCH");
    }

    private static void ValidateTarget(WorkspaceSessionTarget target)
    {
        if (target.WorkspaceId == Guid.Empty || target.InstanceId == Guid.Empty || target.RunId == Guid.Empty ||
            target.Kind is not ("ide" or "terminal" or "debug" or "preview") ||
            (target.Kind is "debug" or "preview" && target.RunId is null) ||
            target.Name is not { Length: > 0 and <= 64 } ||
            target.Name.Any(c => !(char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '-')) ||
            target.Origin is not { Length: > 0 and <= 300 } ||
            !Uri.TryCreate(target.Origin, UriKind.Absolute, out var origin) ||
            origin.Scheme is not ("http" or "https") || origin.UserInfo.Length != 0 || origin.Host.Length == 0 ||
            origin.GetLeftPart(UriPartial.Authority) != target.Origin)
            throw new ArgumentException("WORKSPACE_SESSION_TARGET_INVALID");
    }

    private static string Digest(string ticket, Guid sessionId, TerminalActor actor, WorkspaceDefinition workspace, WorkspaceSessionTarget target) =>
        Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            Domain = "whaledeck-development-session-v1",
            Ticket = ticket,
            SessionId = sessionId,
            actor.Subject,
            actor.LoginBinding,
            workspace.EnvironmentSha256,
            workspace.Version,
            workspace.LifecycleVersion,
            Target = target
        })));
}
