using System.Text.Json.Serialization;
using WhaleDeck.Application.Abstractions;
using WhaleDeck.Application.Models;

namespace WhaleDeck.Application.Services;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record AiProviderDraft(Guid Id, string Name, bool Enabled, int Order);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record AiConnectionDraft(Guid Id, Guid ProviderId, string Name, string Kind, string Protocol,
    string? BaseUrl, string Authentication, bool Enabled, int TimeoutSeconds, int Concurrency);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record AiModelDraft(Guid Id, Guid ConnectionId, string Name, string WireModelId, bool Enabled, string[] DeclaredCapabilities);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record AiPurposeDraft(string Purpose, Guid ModelId, int ContextTokens, int OutputTokens);
public sealed record AiProviderEntry(AiProviderDraft Definition, long Version);
public sealed record AiConnectionEntry(AiConnectionDraft Definition, long Version, string CredentialState);
public sealed record AiModelEntry(AiModelDraft Definition, long Version, string Source, string VerificationState);
public sealed record AiPurposeEntry(AiPurposeDraft Definition, long Version);
public sealed record AiProviderRegistry(long Version, AiProviderEntry[] Providers, AiConnectionEntry[] Connections,
    AiModelEntry[] Models, AiPurposeEntry[] Purposes);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SaveAiProviderRegistry(long ExpectedVersion, AiProviderDraft[] Providers, AiConnectionDraft[] Connections,
    AiModelDraft[] Models, AiPurposeDraft[] Purposes, Guid[] ConfirmedRemovedIds, string[] ConfirmedRemovedPurposes);

public sealed record AiSecretHeader(string Name, string Value)
{
    public override string ToString() => "Credential header [redacted]";
}
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record AiCredentialInput(string? Token, AiSecretHeader[] Headers)
{
    public override string ToString() => "Credential [redacted]";
}
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ChangeAiCredential(long ExpectedVersion, bool Clear, AiCredentialInput? Credential);
public sealed record AiCredentialBinding(string Owner, Guid ConnectionId, string Kind, string Protocol, string? BaseUrl, string Authentication);
public interface IAiCredentialProtector
{
    byte[] Protect(AiCredentialBinding binding, AiCredentialInput input);
    string State(AiCredentialBinding binding, byte[]? protectedValue);
}
public interface IAiProviderRepository
{
    Task<AiProviderRegistry> ReadAsync(string owner, CancellationToken token);
    Task<AiProviderRegistry> SaveAsync(TerminalActor actor, SaveAiProviderRegistry command, DateTimeOffset now,
        Func<CancellationToken, Task> authorize, CancellationToken token);
    Task<AiProviderRegistry> ChangeCredentialAsync(TerminalActor actor, Guid connectionId, long version, byte[]? protectedValue,
        DateTimeOffset now, Func<CancellationToken, Task> authorize, CancellationToken token);
}

public sealed class AiProviderPolicy(string? editOwnGroupIds, string? localConnectionGroupIds)
{
    private readonly TavernAccessPolicy edit = new(editOwnGroupIds);
    private readonly TavernAccessPolicy local = new(localConnectionGroupIds);
    internal bool CanEdit(IReadOnlyCollection<string> groups) => edit.Allows(groups);
    internal bool CanConfigureLocal(IReadOnlyCollection<string> groups) => local.Allows(groups);
}

public sealed class AiProviderRegistryService(TavernAccessPolicy tavernPolicy, AiProviderPolicy policy,
    IPrivilegedIdentityDirectory identities, ILoginSessionRegistry sessions, IAiProviderRepository repository,
    IAiCredentialProtector protector, TimeProvider clock)
{
    public async Task<AiProviderRegistry> ReadAsync(TerminalActor actor, CancellationToken token)
    {
        await AuthorizeAsync(actor, false, token);
        var result = await repository.ReadAsync(actor.Subject, token);
        await AuthorizeAsync(actor, false, token); return result;
    }

    public async Task<AiProviderRegistry> SaveAsync(TerminalActor actor, SaveAiProviderRegistry command, CancellationToken token)
    {
        var frozen = AiProviderRules.Freeze(command);
        AiProviderRules.Validate(frozen, token);
        var local = frozen.Connections.Any(item => item.Kind == "local-http");
        await AuthorizeAsync(actor, local, token);
        var result = await repository.SaveAsync(actor, frozen, clock.GetUtcNow(),
            current => AuthorizeAsync(actor, local, current), token);
        await AuthorizeAsync(actor, false, token); return result;
    }

    public async Task<AiProviderRegistry> ChangeCredentialAsync(TerminalActor actor, Guid connectionId,
        ChangeAiCredential command, CancellationToken token)
    {
        if (connectionId == Guid.Empty || command.ExpectedVersion is < 1 or long.MaxValue ||
            command.Clear == (command.Credential is not null)) throw AiProviderRules.Invalid();
        var input = command.Credential is { } value ? AiProviderRules.Freeze(value) : null;
        await AuthorizeAsync(actor, false, token);
        var saved = await repository.ReadAsync(actor.Subject, token);
        if (saved.Version != command.ExpectedVersion) throw AiProviderRules.Changed();
        var connection = saved.Connections.SingleOrDefault(item => item.Definition.Id == connectionId)?.Definition
            ?? throw new KeyNotFoundException("AI_PROVIDER_NOT_FOUND");
        var local = connection.Kind == "local-http";
        await AuthorizeAsync(actor, local, token);
        byte[]? encrypted = null;
        if (input is not null)
        {
            AiProviderRules.ValidateCredential(connection.Authentication, input);
            encrypted = protector.Protect(Binding(actor.Subject, connection), input);
        }
        var result = await repository.ChangeCredentialAsync(actor, connectionId, command.ExpectedVersion, encrypted,
            clock.GetUtcNow(), current => AuthorizeAsync(actor, local, current), token);
        await AuthorizeAsync(actor, false, token); return result;
    }

    public static AiCredentialBinding Binding(string owner, AiConnectionDraft connection) =>
        new(owner, connection.Id, connection.Kind, connection.Protocol, connection.BaseUrl, connection.Authentication);

    private async Task AuthorizeAsync(TerminalActor actor, bool local, CancellationToken token)
    {
        FileManagementService.ValidateActor(actor);
        if (!await sessions.IsActiveAsync(actor.Subject, actor.LoginBinding, token))
            throw new UnauthorizedAccessException("AI_PROVIDER_MANAGEMENT_NOT_GRANTED");
        var current = await identities.ResolveForPrivilegedActionAsync(actor.Subject, actor.Name, token);
        if (current.Subject != actor.Subject || current.PermissionExpiresAtUtc <= clock.GetUtcNow() ||
            !tavernPolicy.Allows(current.Groups) || !policy.CanEdit(current.Groups) || local && !policy.CanConfigureLocal(current.Groups) ||
            !await sessions.IsActiveAsync(actor.Subject, actor.LoginBinding, token))
            throw new UnauthorizedAccessException("AI_PROVIDER_MANAGEMENT_NOT_GRANTED");
    }
}
