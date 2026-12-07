using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using WhaleDeck.Application.Development;

namespace WhaleDeck.Api.Development;

public sealed record WorkspaceLocalIdePairing(string Origin, string PairingCode, DateTimeOffset ExpiresAtUtc)
{
    public override string ToString() => $"Desktop IDE pairing expires {ExpiresAtUtc:O}";
}

public sealed record WorkspaceLocalIdeAccess(string AccessToken, DateTimeOffset ExpiresAtUtc)
{
    public override string ToString() => $"Desktop IDE access expires {ExpiresAtUtc:O}";
}

public sealed class WorkspaceLocalIdeCredentials(IDataProtectionProvider protection, TimeProvider clock)
{
    private readonly IDataProtector _pairings = protection.CreateProtector("WhaleDeck.DesktopIde.Pairing.v1");
    private readonly IDataProtector _access = protection.CreateProtector("WhaleDeck.DesktopIde.Access.v1");

    public WorkspaceLocalIdePairing Issue(WorkspaceSessionTarget target, WorkspaceSessionGrant grant, string login, string challenge)
    {
        if (!Digest(challenge)) throw new ArgumentException("WORKSPACE_IDE_CHALLENGE_INVALID");
        var pairing = new Pairing(target, grant.SessionId, login, grant.Ticket, challenge, grant.ClaimBeforeUtc);
        return new(target.Origin, _pairings.Protect(JsonSerializer.Serialize(pairing)), grant.ClaimBeforeUtc);
    }

    internal Pairing? ReadPairing(string? code, string? verifier, WorkspaceSessionTarget target)
    {
        if (!Digest(verifier)) return null;
        var pairing = Read<Pairing>(_pairings, code);
        if (pairing is null || pairing.Target != target || pairing.ExpiresAtUtc <= clock.GetUtcNow()) return null;
        return CryptographicOperations.FixedTimeEquals(SHA256.HashData(Encoding.ASCII.GetBytes(verifier!)),
            Convert.FromHexString(pairing.Challenge)) ? pairing : null;
    }

    internal WorkspaceLocalIdeAccess CreateAccess(Pairing pairing, WorkspaceSessionLease lease)
    {
        var access = new Access(pairing.Target, lease.SessionId, pairing.LoginKey, lease.ExpiresAtUtc);
        return new(_access.Protect(JsonSerializer.Serialize(access)), lease.ExpiresAtUtc);
    }

    internal Access? ReadAccess(string? token, WorkspaceSessionTarget target)
    {
        var access = Read<Access>(_access, token);
        return access is not null && access.Target == target && access.ExpiresAtUtc > clock.GetUtcNow() ? access : null;
    }

    internal static bool Digest(string? value) => value is { Length: 64 } &&
        value.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');

    private static T? Read<T>(IDataProtector protector, string? token) where T : class
    {
        if (token is not { Length: > 0 and <= 4096 }) return null;
        try { return JsonSerializer.Deserialize<T>(protector.Unprotect(token)); }
        catch (Exception error) when (error is CryptographicException or JsonException or FormatException) { return null; }
    }

    internal sealed record Pairing(WorkspaceSessionTarget Target, Guid SessionId, string LoginKey, string Ticket,
        string Challenge, DateTimeOffset ExpiresAtUtc)
    {
        public override string ToString() => $"Desktop IDE pairing {SessionId:D}";
    }

    internal sealed record Access(WorkspaceSessionTarget Target, Guid SessionId, string LoginKey, DateTimeOffset ExpiresAtUtc)
    {
        public override string ToString() => $"Desktop IDE access {SessionId:D}";
    }
}
