using WhaleDeck.Application.Abstractions;
using WhaleDeck.Application.Models;

namespace WhaleDeck.Application.Services;

public sealed record TavernCharacterDraft(
    string? Name, string? Description, string? Personality, string? Scenario,
    string? Greeting, string[]? AlternateGreetings, string? ExampleDialogue);
public sealed record TavernCharacter(
    Guid Id, long Version, TavernCharacterDraft Draft, DateTimeOffset UpdatedAtUtc);
public sealed record TavernCharacterSummary(Guid Id, string Name, long Version, DateTimeOffset UpdatedAtUtc);
public sealed record TavernCharacterPage(TavernCharacterSummary[] Items, int? NextOffset);
public sealed record SaveTavernCharacter(long ExpectedVersion, TavernCharacterDraft Draft);
public sealed record CopyTavernCharacter(Guid Id, long SourceVersion, string Name);

public interface ITavernCharacterRepository
{
    Task<TavernCharacterPage> ListAsync(string owner, string search, int offset, int take, CancellationToken token);
    Task<TavernCharacter?> FindAsync(string owner, Guid id, CancellationToken token);
    Task<TavernCharacter> CreateAsync(TerminalActor actor, Guid id, TavernCharacterDraft draft,
        DateTimeOffset now, string action, CancellationToken token);
    Task<TavernCharacter> UpdateAsync(TerminalActor actor, Guid id, long expectedVersion, TavernCharacterDraft draft,
        DateTimeOffset now, CancellationToken token);
    Task DeleteAsync(TerminalActor actor, Guid id, long expectedVersion, DateTimeOffset now, CancellationToken token);
}

public sealed class TavernAccessPolicy(string? groupIds)
{
    private readonly HashSet<Guid> _groups = (groupIds ?? "")
        .Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
        .Select(value => Guid.TryParseExact(value, "D", out var id) && id != Guid.Empty
            ? id : throw new InvalidOperationException("Tavern use groups must be Authentik group UUIDs."))
        .ToHashSet();

    public bool Enabled => _groups.Count != 0;
    public bool Allows(IReadOnlyCollection<string> groups) =>
        groups.Any(value => Guid.TryParseExact(value, "D", out var id) && _groups.Contains(id));
}

public sealed class TavernCharacters(
    TavernAccessPolicy policy, IPrivilegedIdentityDirectory identities, ILoginSessionRegistry sessions,
    ITavernCharacterRepository repository, TimeProvider clock)
{
    public async Task<bool> CanUseAsync(TerminalActor actor, CancellationToken token)
    {
        FileManagementService.ValidateActor(actor);
        if (!policy.Enabled || !await sessions.IsActiveAsync(actor.Subject, actor.LoginBinding, token))
            return false;
        var identity = await identities.ResolveForPrivilegedActionAsync(actor.Subject, actor.Name, token);
        return identity.Subject == actor.Subject && identity.PermissionExpiresAtUtc > clock.GetUtcNow() &&
            policy.Allows(identity.Groups) && await sessions.IsActiveAsync(actor.Subject, actor.LoginBinding, token);
    }

    public async Task<TavernCharacterPage> ListAsync(
        TerminalActor actor, string? search, int offset, int take, CancellationToken token)
    {
        await RequireAccessAsync(actor, token);
        if (offset < 0 || offset > int.MaxValue - 100 || take is < 1 or > 100)
            throw new ArgumentException("TAVERN_CHARACTER_PAGE_INVALID");
        return await repository.ListAsync(actor.Subject, Text(search?.Trim(), 120), offset, take, token);
    }

    public async Task<TavernCharacter> GetAsync(TerminalActor actor, Guid id, CancellationToken token)
    {
        await RequireAccessAsync(actor, token);
        return await FindAsync(actor.Subject, id, token);
    }

    public async Task<TavernCharacter> SaveAsync(
        TerminalActor actor, Guid id, SaveTavernCharacter command, CancellationToken token)
    {
        await RequireAccessAsync(actor, token);
        if (id == Guid.Empty || command.ExpectedVersion < 0 || command.Draft is null)
            throw new ArgumentException("TAVERN_CHARACTER_SAVE_INVALID");
        var draft = Normalize(command.Draft);
        var now = clock.GetUtcNow();
        return command.ExpectedVersion == 0
            ? await repository.CreateAsync(actor, id, draft, now, "tavern.character.create", token)
            : await repository.UpdateAsync(actor, id, command.ExpectedVersion, draft, now, token);
    }

    public async Task<TavernCharacter> CopyAsync(
        TerminalActor actor, Guid source, CopyTavernCharacter command, CancellationToken token)
    {
        await RequireAccessAsync(actor, token);
        if (command.Id == Guid.Empty || command.Id == source || command.SourceVersion < 1)
            throw new ArgumentException("TAVERN_CHARACTER_COPY_INVALID");
        var original = await FindAsync(actor.Subject, source, token);
        if (original.Version != command.SourceVersion)
            throw new InvalidOperationException("TAVERN_CHARACTER_VERSION_CHANGED");
        return await repository.CreateAsync(actor, command.Id, original.Draft with { Name = Name(command.Name) },
            clock.GetUtcNow(), "tavern.character.copy", token);
    }

    public async Task DeleteAsync(TerminalActor actor, Guid id, long expectedVersion, CancellationToken token)
    {
        await RequireAccessAsync(actor, token);
        if (expectedVersion < 1)
            throw new ArgumentException("TAVERN_CHARACTER_DELETE_INVALID");
        await repository.DeleteAsync(actor, id, expectedVersion, clock.GetUtcNow(), token);
    }

    private async Task RequireAccessAsync(TerminalActor actor, CancellationToken token)
    {
        if (!await CanUseAsync(actor, token))
            throw new UnauthorizedAccessException("TAVERN_USE_NOT_GRANTED");
    }

    private async Task<TavernCharacter> FindAsync(string owner, Guid id, CancellationToken token) =>
        await repository.FindAsync(owner, id, token) ?? throw new KeyNotFoundException("TAVERN_CHARACTER_NOT_FOUND");

    private static TavernCharacterDraft Normalize(TavernCharacterDraft draft)
    {
        var alternate = draft.AlternateGreetings ?? [];
        if (alternate.Length > 16)
            throw new ArgumentException("TAVERN_CHARACTER_ALTERNATES_INVALID");
        return new(Name(draft.Name), Text(draft.Description, 16000, true), Text(draft.Personality, 8000, true),
            Text(draft.Scenario, 8000, true), Text(draft.Greeting, 8000, true),
            [.. alternate.Select(value => Text(value, 8000, true))], Text(draft.ExampleDialogue, 16000, true));
    }

    private static string Name(string? value)
    {
        var name = Text(value?.Trim(), 120);
        return name.Length > 0 ? name : throw new ArgumentException("TAVERN_CHARACTER_NAME_REQUIRED");
    }

    private static string Text(string? value, int maxLength, bool multiline = false)
    {
        value ??= "";
        if (value.Length > maxLength || value.Any(character => char.IsControl(character) &&
            !(multiline && character is '\n' or '\r' or '\t')))
            throw new ArgumentException("TAVERN_CHARACTER_TEXT_INVALID");
        return value;
    }
}
