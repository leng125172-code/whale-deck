using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using WhaleDeck.Application.Development;

namespace WhaleDeck.Api.Development;

public sealed record WorkspaceIdeLaunch(string Action, string Handoff, DateTimeOffset ExpiresAtUtc)
{
    public override string ToString() => $"Workspace IDE launch expires {ExpiresAtUtc:O}";
}

public sealed class WorkspaceIdeHandoff(IDataProtectionProvider protection, TimeProvider clock)
{
    private readonly IDataProtector _handoff = protection.CreateProtector("WhaleDeck.WorkspaceIde.Handoff.v1");
    private readonly IDataProtector _browser = protection.CreateProtector("WhaleDeck.WorkspaceIde.Browser.v1");

    public WorkspaceIdeLaunch Create(WorkspaceSessionTarget target, WorkspaceSessionGrant grant, string loginKey)
    {
        var value = new Bootstrap(target.WorkspaceId, target.InstanceId, grant.SessionId, loginKey,
            grant.Ticket, target.Origin, grant.ClaimBeforeUtc, target.Kind, target.Name, target.RunId);
        return new(target.Origin + WorkspaceIdeRoutes.RedeemPath, _handoff.Protect(JsonSerializer.Serialize(value)),
            grant.ClaimBeforeUtc);
    }

    public Bootstrap? ReadHandoff(string? token, WorkspaceSessionTarget target)
    {
        var value = Read<Bootstrap>(_handoff, token);
        return value is not null && value.WorkspaceId == target.WorkspaceId && value.InstanceId == target.InstanceId &&
            Matches(target, value.Kind, value.Name, value.RunId) && value.Origin == target.Origin &&
            value.ClaimBeforeUtc > clock.GetUtcNow() ? value : null;
    }

    public string CreateCookie(Bootstrap handoff, WorkspaceSessionLease lease) =>
        _browser.Protect(JsonSerializer.Serialize(new Browser(handoff.WorkspaceId, handoff.InstanceId, handoff.SessionId,
            handoff.LoginKey, handoff.Origin, lease.ExpiresAtUtc, handoff.Kind, handoff.Name, handoff.RunId)));

    public Browser? ReadCookie(string? token, WorkspaceSessionTarget target)
    {
        var value = Read<Browser>(_browser, token);
        return value is not null && value.WorkspaceId == target.WorkspaceId && value.InstanceId == target.InstanceId &&
            Matches(target, value.Kind, value.Name, value.RunId) && value.Origin == target.Origin &&
            value.ExpiresAtUtc > clock.GetUtcNow() ? value : null;
    }

    // Before preview support, protected IDE values did not carry these fields.
    private static bool Matches(WorkspaceSessionTarget target, string? kind, string? name, Guid? run) =>
        (kind ?? "ide") == target.Kind && (name ?? "code-server") == target.Name && run == target.RunId;

    private static T? Read<T>(IDataProtector protector, string? token) where T : class
    {
        if (token is not { Length: > 0 and <= 4096 }) return null;
        try { return JsonSerializer.Deserialize<T>(protector.Unprotect(token)); }
        catch (Exception error) when (error is CryptographicException or JsonException or FormatException)
        { return null; }
    }

    public sealed record Bootstrap(Guid WorkspaceId, Guid InstanceId, Guid SessionId, string LoginKey,
        string Ticket, string Origin, DateTimeOffset ClaimBeforeUtc, string? Kind = null, string? Name = null, Guid? RunId = null)
    {
        public override string ToString() => $"Workspace IDE bootstrap {SessionId:D}";
    }

    public sealed record Browser(Guid WorkspaceId, Guid InstanceId, Guid SessionId, string LoginKey,
        string Origin, DateTimeOffset ExpiresAtUtc, string? Kind = null, string? Name = null, Guid? RunId = null)
    {
        public override string ToString() => $"Workspace IDE browser session {SessionId:D}";
    }
}
