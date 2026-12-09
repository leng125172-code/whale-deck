using System.Text;
using System.Text.Json;
using WhaleDeck.Application.Models;

namespace WhaleDeck.Application.Services;

public sealed record TavernPersona(Guid Id, string? Name, string? Title, string? Description,
    string? Position, int Depth, string? Role);
public sealed record TavernPersonaDraft(TavernPersona[]? Personas, Guid? ActiveId, Guid? DefaultId,
    TavernPersonaCharacterConnection[]? CharacterConnections = null, bool? AllowMultipleCharacterConnections = null, bool? AutoLock = null);
public sealed record TavernPersonaSettings(long Version, TavernPersonaDraft Draft, Guid[]? AvatarIds = null,
    TavernPersonaCharacterName[]? CharacterNames = null, TavernPersonaWorldBookBinding[]? WorldBookBindings = null);
public sealed record SaveTavernPersonas(long ExpectedVersion, TavernPersonaDraft? Draft,
    Guid? ConversationId = null, long? ConversationVersion = null);
public sealed record TavernPersonaIdentity(Guid? Id, string Name, long SettingsVersion = 0);
public sealed record TavernPersonaSelection(Guid? Id, long SettingsVersion);
public sealed record SyncTavernPersona(long ExpectedVersion, TavernPersonaSelection? Persona);

public interface ITavernPersonaRepository
{
    Task<TavernPersonaSettings> ReadAsync(string owner, CancellationToken token);
    Task<TavernPersonaConversionSnapshot> ReadConversionAsync(string owner, Guid character, CancellationToken token);
    Task<TavernPersonaSettings> ConvertAsync(TerminalActor actor, Guid character, ConvertTavernCharacterPersona command, DateTimeOffset now, Func<CancellationToken, Task> authorize, CancellationToken token);
    Task<TavernPersonaSettings> ExportAsync(TerminalActor actor, DateTimeOffset now, Func<CancellationToken, Task> authorize, CancellationToken token);
    Task<TavernPersonaSettings> RestoreAsync(TerminalActor actor, SaveTavernPersonas command,
        TavernPersonaWorldBookReference[]? references, TavernPersonaWorldBookBinding[]? expectedBindings,
        DateTimeOffset now, Func<CancellationToken, Task> authorize, CancellationToken token);
    Task<TavernPersonaEntry> EnterAsync(TerminalActor actor, Guid id, EnterTavernPersona command, DateTimeOffset now, Func<CancellationToken, Task> authorize, CancellationToken token);
    Task<TavernPersonaEntry> BindChatAsync(TerminalActor actor, Guid id, BindTavernChatPersona command, DateTimeOffset now, Func<CancellationToken, Task> authorize, CancellationToken token);
    Task<byte[]?> ReadAvatarAsync(string owner, Guid id, CancellationToken token);
    Task<TavernPersonaSettings> SaveAvatarAsync(TerminalActor actor, Guid id, long version, byte[]? image,
        DateTimeOffset now, Func<CancellationToken, Task> authorize, CancellationToken token);
    Task<TavernPersonaSettings> SaveAsync(TerminalActor actor, SaveTavernPersonas command,
        DateTimeOffset now, Func<CancellationToken, Task> authorize, CancellationToken token);
}

public sealed partial class TavernPersonas(TavernCharacters access, ITavernPersonaRepository repository, TimeProvider time)
{
    public const int MaximumBytes = 256 * 1024;
    public static TavernPersonaSettings Empty => new(0, new([], null, null, [], false, false), WorldBookBindings: []);

    public async Task<TavernPersonaEntry> EnterAsync(TerminalActor actor, Guid id, EnterTavernPersona command, CancellationToken token)
    {
        await access.RequireAccessAsync(actor, token);
        if (id == Guid.Empty || command.ExpectedVersion < 0 || command.Choice == Guid.Empty) throw Invalid();
        var result = await repository.EnterAsync(actor, id, command, time.GetUtcNow(), current => access.RequireAccessAsync(actor, current), token);
        await access.RequireAccessAsync(actor, token);
        return result;
    }

    public async Task<TavernPersonaEntry> BindChatAsync(TerminalActor actor, Guid id, BindTavernChatPersona command, CancellationToken token)
    {
        await access.RequireAccessAsync(actor, token);
        if (id == Guid.Empty || command.ExpectedVersion < 0 || command.ConversationVersion < 1 || command.PersonaId == Guid.Empty) throw Invalid();
        var result = await repository.BindChatAsync(actor, id, command, time.GetUtcNow(), current => access.RequireAccessAsync(actor, current), token);
        await access.RequireAccessAsync(actor, token);
        return result;
    }

    public async Task<byte[]?> ReadAvatarAsync(TerminalActor actor, Guid id, bool still, CancellationToken token)
    {
        await access.RequireAccessAsync(actor, token);
        var image = await repository.ReadAvatarAsync(actor.Subject, id, token);
        await access.RequireAccessAsync(actor, token);
        return image is not null && still ? TavernPngCard.StillImage(image) : image;
    }

    public async Task<TavernPersonaSettings> SaveAvatarAsync(TerminalActor actor, Guid id, long version,
        Stream? input, CancellationToken token)
    {
        await access.RequireAccessAsync(actor, token);
        if (id == Guid.Empty || version < 1) throw new ArgumentException("TAVERN_PERSONA_AVATAR_INVALID");
        var current = await repository.ReadAsync(actor.Subject, token);
        if (!current.Draft.Personas!.Any(item => item.Id == id)) throw new KeyNotFoundException("TAVERN_PERSONA_NOT_FOUND");
        if (current.Version != version) throw new InvalidOperationException("TAVERN_PERSONA_CHANGED");
        byte[]? image = null;
        if (input is not null)
        {
            using var output = new MemoryStream();
            var buffer = new byte[16384];
            int count;
            while ((count = await input.ReadAsync(buffer, token)) != 0)
            {
                if (output.Length + count > TavernPngCard.MaximumImageBytes)
                    throw new ArgumentException("TAVERN_PERSONA_AVATAR_LIMIT");
                output.Write(buffer, 0, count);
            }
            try { image = TavernPngCard.ReadImage(output.ToArray(), token); }
            catch (ArgumentException error) when (error.Message == "TAVERN_CHARACTER_PNG_INVALID")
            { throw new ArgumentException("TAVERN_PERSONA_AVATAR_INVALID", error); }
        }
        await access.RequireAccessAsync(actor, token);
        var result = await repository.SaveAvatarAsync(actor, id, version, image, time.GetUtcNow(), currentToken => access.RequireAccessAsync(actor, currentToken), token);
        await access.RequireAccessAsync(actor, token);
        return result;
    }

    public async Task<TavernPersonaSettings> ReadAsync(TerminalActor actor, CancellationToken token)
    {
        await access.RequireAccessAsync(actor, token);
        var result = await repository.ReadAsync(actor.Subject, token);
        await access.RequireAccessAsync(actor, token);
        return result;
    }

    public async Task<TavernPersonaSettings> SaveAsync(TerminalActor actor, SaveTavernPersonas command, CancellationToken token)
    {
        await access.RequireAccessAsync(actor, token);
        if (command.ExpectedVersion < 0 || command.Draft is not { } draft) throw Invalid();
        if (command.ConversationId == Guid.Empty || command.ConversationVersion < 1 ||
            (command.ConversationId.HasValue != command.ConversationVersion.HasValue)) throw Invalid();
        Validate(draft);
        var result = await repository.SaveAsync(actor, command, time.GetUtcNow(), current => access.RequireAccessAsync(actor, current), token);
        await access.RequireAccessAsync(actor, token);
        return result;
    }

    public static void Validate(TavernPersonaDraft draft)
    {
        if (draft.Personas is not { Length: <= 64 } personas) throw Invalid();
        var ids = new HashSet<Guid>();
        foreach (var persona in personas)
        {
            if (persona is null || persona.Id == Guid.Empty || !ids.Add(persona.Id) ||
                string.IsNullOrWhiteSpace(persona.Name) || persona.Name != persona.Name.Trim() ||
                persona.Position is not ("none" or "prompt" or "history" or "top-author-note" or "bottom-author-note") ||
                persona.Role is not ("system" or "user" or "assistant") || persona.Depth is < 0 or > 10000)
                throw Invalid();
            Text(persona.Name, 120, false); Text(persona.Title, 120, false); Text(persona.Description, 16000, true);
        }
        if ((draft.ActiveId is { } active && !ids.Contains(active)) ||
            (draft.DefaultId is { } fallback && !ids.Contains(fallback)) ||
            Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(draft)) > MaximumBytes) throw Invalid();
        if (draft.CharacterConnections is { } connections)
        {
            if (connections.Length > 1024 || connections.Any(item => item is null || item.CharacterId == Guid.Empty || !ids.Contains(item.PersonaId)) ||
                connections.Distinct().Count() != connections.Length ||
                (draft.AllowMultipleCharacterConnections == false && connections.Select(item => item.CharacterId).Distinct().Count() != connections.Length))
                throw Invalid();
        }
    }

    public static TavernPersona? Resolve(TavernPersonaSettings settings, TavernPersonaSelection? selection = null)
    {
        if (selection is not null && (selection.SettingsVersion != settings.Version || selection.Id == Guid.Empty))
            throw new InvalidOperationException("TAVERN_PERSONA_CHANGED");
        if (selection is not null && selection.Id is null) return null;
        var id = selection?.Id ?? settings.Draft.ActiveId ?? settings.Draft.DefaultId;
        var persona = settings.Draft.Personas!.SingleOrDefault(item => item.Id == id);
        if (selection is not null && persona is null) throw new KeyNotFoundException("TAVERN_PERSONA_NOT_FOUND");
        return persona;
    }

    private static void Text(string? text, int maximum, bool multiline)
    {
        if (text is null || text.Length > maximum || text.Any(c => char.IsControl(c) &&
                !(multiline && c is '\r' or '\n' or '\t'))) throw Invalid();
        for (var i = 0; i < text.Length; i++)
        {
            if (!char.IsSurrogate(text[i])) continue;
            if (!char.IsHighSurrogate(text[i]) || i + 1 >= text.Length || !char.IsLowSurrogate(text[++i])) throw Invalid();
        }
    }

    private static ArgumentException Invalid() => new("TAVERN_PERSONA_INVALID");
}
