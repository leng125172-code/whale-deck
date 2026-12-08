using System.Text.Json;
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
public sealed record TavernCharacterAccess(bool Allowed, bool CanTransfer);
public sealed record TavernStoredCard(TavernCharacter Character, string? SourceJson, byte[]? Image);
public sealed record SaveTavernCharacter(long ExpectedVersion, TavernCharacterDraft Draft);
public sealed record CopyTavernCharacter(Guid Id, long SourceVersion, string Name);
public sealed record ImportTavernCharacterLink(string? Url);

public interface ITavernCardLinkSource
{
    Task<byte[]> DownloadAsync(string? url, CancellationToken token);
}

public interface ITavernCharacterRepository
{
    Task<TavernCharacterPage> ListAsync(string owner, string search, int offset, int take, CancellationToken token);
    Task<TavernCharacter?> FindAsync(string owner, Guid id, CancellationToken token);
    Task<TavernStoredCard?> FindCardAsync(string owner, Guid id, bool includeImage, CancellationToken token);
    Task<TavernCharacter> CreateAsync(TerminalActor actor, Guid id, TavernCharacterDraft draft,
        DateTimeOffset now, string action, CancellationToken token, string? sourceJson = null, byte[]? image = null);
    Task<TavernCharacter> UpdateAsync(TerminalActor actor, Guid id, long expectedVersion, TavernCharacterDraft draft,
        DateTimeOffset now, CancellationToken token, string? sourceJson = null, byte[]? image = null);
    Task DeleteAsync(TerminalActor actor, Guid id, long expectedVersion, DateTimeOffset now, CancellationToken token);
}

public sealed class TavernAccessPolicy(string? groupIds, string? transferGroupIds = null)
{
    private readonly HashSet<Guid> _groups = Parse(groupIds);
    private readonly HashSet<Guid> _transferGroups = Parse(transferGroupIds);

    public bool Enabled => _groups.Count != 0;
    public bool Allows(IReadOnlyCollection<string> groups) => Matches(groups, _groups);
    public bool AllowsTransfer(IReadOnlyCollection<string> groups) => Matches(groups, _transferGroups);

    private static bool Matches(IReadOnlyCollection<string> groups, HashSet<Guid> approved) =>
        groups.Any(value => Guid.TryParseExact(value, "D", out var id) && approved.Contains(id));

    private static HashSet<Guid> Parse(string? value) => (value ?? "")
        .Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
        .Select(part => Guid.TryParseExact(part, "D", out var id) && id != Guid.Empty
            ? id : throw new InvalidOperationException("Tavern groups must be Authentik group UUIDs."))
        .ToHashSet();
}

public sealed class TavernCharacters(
    TavernAccessPolicy policy, IPrivilegedIdentityDirectory identities, ILoginSessionRegistry sessions,
    ITavernCharacterRepository repository, TimeProvider clock)
{
    public async Task<bool> CanUseAsync(TerminalActor actor, CancellationToken token) =>
        (await AccessAsync(actor, token)).Allowed;

    public async Task<TavernCharacterAccess> AccessAsync(TerminalActor actor, CancellationToken token)
    {
        FileManagementService.ValidateActor(actor);
        if (!policy.Enabled || !await sessions.IsActiveAsync(actor.Subject, actor.LoginBinding, token))
            return new(false, false);
        var identity = await identities.ResolveForPrivilegedActionAsync(actor.Subject, actor.Name, token);
        var allowed = identity.Subject == actor.Subject && identity.PermissionExpiresAtUtc > clock.GetUtcNow() &&
            policy.Allows(identity.Groups) && await sessions.IsActiveAsync(actor.Subject, actor.LoginBinding, token);
        return new(allowed, allowed && policy.AllowsTransfer(identity.Groups));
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
        var original = await FindCardAsync(actor.Subject, source, includeImage: true, token);
        if (original.Character.Version != command.SourceVersion)
            throw new InvalidOperationException("TAVERN_CHARACTER_VERSION_CHANGED");
        return await repository.CreateAsync(actor, command.Id, original.Character.Draft with { Name = Name(command.Name) },
            clock.GetUtcNow(), "tavern.character.copy", token, original.SourceJson, original.Image);
    }

    public async Task<TavernCharacter> ImportAsync(
        TerminalActor actor, Guid id, long expectedVersion, JsonElement card, CancellationToken token)
    {
        await RequireTransferAsync(actor, token);
        var parsed = TavernCharacterCard.Read(card);
        return await SaveImportAsync(actor, id, expectedVersion, parsed.Draft, parsed.SourceJson, null, token);
    }

    public async Task<TavernCharacter> ImportLinkAsync(TerminalActor actor, Guid id, long expectedVersion,
        ImportTavernCharacterLink command, ITavernCardLinkSource source, CancellationToken token)
    {
        await RequireTransferAsync(actor, token);
        ValidateImport(id, expectedVersion);
        if (expectedVersion > 0 && (await FindAsync(actor.Subject, id, token)).Version != expectedVersion)
            throw new InvalidOperationException("TAVERN_CHARACTER_VERSION_CHANGED");

        var bytes = await source.DownloadAsync(command.Url, token);
        await RequireTransferAsync(actor, token);
        if (TavernPngCard.HasSignature(bytes))
            return await SavePngAsync(actor, id, expectedVersion, bytes, token);

        if (bytes.Length is 0 or > TavernCharacterCard.MaximumBytes)
            throw new ArgumentException("TAVERN_CHARACTER_CARD_INVALID");
        try
        {
            var utf8 = bytes.AsMemory();
            if (utf8.Span.StartsWith(new byte[] { 0xEF, 0xBB, 0xBF })) utf8 = utf8[3..];
            using var json = JsonDocument.Parse(utf8);
            var parsed = TavernCharacterCard.Read(json.RootElement);
            return await SaveImportAsync(actor, id, expectedVersion, parsed.Draft, parsed.SourceJson, null, token);
        }
        catch (JsonException) { throw new ArgumentException("TAVERN_CHARACTER_CARD_INVALID"); }
    }

    public async Task<TavernCharacter> ImportPngAsync(TerminalActor actor, Guid id, long expectedVersion,
        Stream input, CancellationToken token)
    {
        await RequireTransferAsync(actor, token);
        using var buffer = new MemoryStream();
        var block = new byte[64 * 1024];
        int read;
        while ((read = await input.ReadAsync(block, token)) != 0)
        {
            if (buffer.Length + read > TavernPngCard.MaximumBytes)
                throw new ArgumentException("TAVERN_CHARACTER_PNG_TOO_LARGE");
            buffer.Write(block, 0, read);
        }
        return await SavePngAsync(actor, id, expectedVersion, buffer.GetBuffer().AsMemory(0, (int)buffer.Length), token);
    }

    private async Task<TavernCharacter> SavePngAsync(TerminalActor actor, Guid id, long expectedVersion,
        ReadOnlyMemory<byte> bytes, CancellationToken token)
    {
        var file = TavernPngCard.Read(bytes.Span, token);
        try
        {
            using var json = JsonDocument.Parse(file.Metadata);
            var parsed = TavernCharacterCard.Read(json.RootElement);
            if (parsed.Version3 != file.Version3)
                throw new ArgumentException("TAVERN_PNG_CARD_VERSION_MISMATCH");
            return await SaveImportAsync(actor, id, expectedVersion, parsed.Draft, parsed.SourceJson, file.Image, token);
        }
        catch (JsonException) { throw new ArgumentException("TAVERN_CHARACTER_CARD_INVALID"); }
    }

    public async Task<byte[]> ExportAsync(TerminalActor actor, Guid id, CancellationToken token)
    {
        await RequireTransferAsync(actor, token);
        var stored = await FindCardAsync(actor.Subject, id, includeImage: false, token);
        return TavernCharacterCard.Write(stored.Character.Draft, stored.SourceJson);
    }

    public async Task<byte[]> ExportPngAsync(TerminalActor actor, Guid id, CancellationToken token)
    {
        await RequireTransferAsync(actor, token);
        var stored = await FindCardAsync(actor.Subject, id, includeImage: true, token);
        var json = TavernCharacterCard.Write(stored.Character.Draft, stored.SourceJson, out var version3);
        return TavernPngCard.Write(stored.Image, json, version3);
    }

    private async Task<TavernCharacter> SaveImportAsync(TerminalActor actor, Guid id, long expectedVersion,
        TavernCharacterDraft input, string source, byte[]? image, CancellationToken token)
    {
        ValidateImport(id, expectedVersion);
        var draft = Normalize(input);
        var now = clock.GetUtcNow();
        return expectedVersion == 0
            ? await repository.CreateAsync(actor, id, draft, now, "tavern.character.import", token, source, image)
            : await repository.UpdateAsync(actor, id, expectedVersion, draft, now, token, source, image);
    }

    private static void ValidateImport(Guid id, long expectedVersion)
    {
        if (id == Guid.Empty || expectedVersion < 0)
            throw new ArgumentException("TAVERN_CHARACTER_IMPORT_INVALID");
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

    private async Task<TavernStoredCard> FindCardAsync(string owner, Guid id, bool includeImage, CancellationToken token) =>
        await repository.FindCardAsync(owner, id, includeImage, token) ?? throw new KeyNotFoundException("TAVERN_CHARACTER_NOT_FOUND");

    private async Task RequireTransferAsync(TerminalActor actor, CancellationToken token)
    {
        if (!(await AccessAsync(actor, token)).CanTransfer)
            throw new UnauthorizedAccessException("TAVERN_TRANSFER_NOT_GRANTED");
    }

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
