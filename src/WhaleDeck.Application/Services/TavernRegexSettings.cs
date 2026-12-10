using System.Text.Json;
using WhaleDeck.Application.Models;

namespace WhaleDeck.Application.Services;

public sealed record TavernRegexSettings(Guid TargetId, long Version, bool Enabled, TavernRegexScript[] Scripts);
public sealed record SaveTavernRegexSettings(long ExpectedVersion, bool Enabled, TavernRegexScript[]? Scripts);
public sealed record MoveTavernRegexScript(Guid TargetId, long ExpectedVersion, long TargetExpectedVersion, string ScriptId);
public sealed record TavernRegexMoveResult(TavernRegexSettings Source, TavernRegexSettings Target);
public sealed record TavernRegexSnapshot(TavernRegexSettings Global, TavernRegexSettings Character)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public TavernRegexRules Rules => new(Global.Scripts, [], Character.Scripts, CharacterAllowed: Character.Enabled, Disabled: !Global.Enabled);
}
public sealed record TestTavernRegex(Guid ConversationId, long ConversationVersion, long GlobalVersion, long CharacterVersion,
    string Text, TavernRegexContext Context, TavernPersonaSelection? Persona = null, TavernTimeRequest? Time = null);
public sealed record TavernRegexInspection(long GlobalVersion, long CharacterVersion, long ConversationVersion,
    TavernRegexResult Result, bool Persisted = false, TavernTimeEnvironment? MacroTime = null);

public interface ITavernRegexSettingsRepository
{
    Task<TavernRegexSettings> ReadAsync(string owner, Guid target, CancellationToken token);
    Task<TavernRegexSettings> SaveAsync(TerminalActor actor, Guid target, SaveTavernRegexSettings command,
        string action, DateTimeOffset now, Func<CancellationToken, Task> authorize, CancellationToken token);
    Task<TavernRegexMoveResult> MoveAsync(TerminalActor actor, Guid source, MoveTavernRegexScript command,
        DateTimeOffset now, Func<CancellationToken, Task> authorize, CancellationToken token);
}

public sealed class TavernRegexSettingsService(TavernCharacters access, ITavernRegexSettingsRepository repository,
    ITavernConversationRepository conversations, ITavernRegexRuntimeFactory runtimes, TimeProvider clock, TavernTimeOperations times)
{
    public const int MaximumScripts = 64;
    // Typed fields and their opaque source coexist; the portable projection stays limited to one MiB.
    public const int MaximumStoredBytes = 2 * TavernRegex.MaximumTextBytes + 64 * 1024;
    private static readonly Lock PreviewLock = new();
    private static readonly HashSet<string> PreviewOwners = new(StringComparer.Ordinal);
    public static TavernRegexSettings Empty(Guid target) => new(target, 0, target == Guid.Empty, []);
    public static TavernRegexSettings FromCard(Guid target, string? source) =>
        new(target, 0, false, TavernCharacterCard.ReadRegex(source) ?? []);

    public async Task<TavernRegexSettings> ReadAsync(TerminalActor actor, Guid target, CancellationToken token)
    {
        await access.RequireAccessAsync(actor, token);
        var result = await repository.ReadAsync(actor.Subject, target, token);
        await access.RequireAccessAsync(actor, token); return result;
    }

    public async Task<TavernRegexSettings> SaveAsync(TerminalActor actor, Guid target, SaveTavernRegexSettings command, CancellationToken token)
    {
        await access.RequireAccessAsync(actor, token); Validate(command);
        var result = await repository.SaveAsync(actor, target, command, "save", clock.GetUtcNow(),
            current => access.RequireAccessAsync(actor, current), token);
        await access.RequireAccessAsync(actor, token); return result;
    }

    public async Task<TavernRegexMoveResult> MoveAsync(TerminalActor actor, Guid source, MoveTavernRegexScript command, CancellationToken token)
    {
        await access.RequireAccessAsync(actor, token);
        if (source == command.TargetId || command.ExpectedVersion < 0 || command.TargetExpectedVersion < 0 ||
            string.IsNullOrWhiteSpace(command.ScriptId) || command.ScriptId.Length > 128) throw Invalid();
        var result = await repository.MoveAsync(actor, source, command, clock.GetUtcNow(), current => access.RequireAccessAsync(actor, current), token);
        await access.RequireAccessAsync(actor, token); return result;
    }

    public async Task<TavernRegexSettings> ImportAsync(TerminalActor actor, Guid target, long version, Stream input, CancellationToken token)
    {
        await access.RequireAccessAsync(actor, token);
        if (version < 0) throw Invalid();
        var saved = await repository.ReadAsync(actor.Subject, target, token);
        if (saved.Version != version) throw Changed();
        using var memory = new MemoryStream(); var buffer = new byte[16384]; int count;
        while ((count = await input.ReadAsync(buffer, token)) > 0)
        {
            if (memory.Length + count > TavernRegex.MaximumTextBytes) throw new ArgumentException("TAVERN_REGEX_LIMIT");
            memory.Write(buffer, 0, count);
        }
        var scripts = TavernRegexJson.Read(memory.ToArray());
        var command = new SaveTavernRegexSettings(version, saved.Enabled, scripts); Validate(command);
        var result = await repository.SaveAsync(actor, target, command, "import", clock.GetUtcNow(), current => access.RequireAccessAsync(actor, current), token);
        await access.RequireAccessAsync(actor, token); return result;
    }

    public async Task<byte[]> ExportAsync(TerminalActor actor, Guid target, long version, CancellationToken token)
    {
        await access.RequireAccessAsync(actor, token);
        if (version < 0) throw Invalid();
        var saved = await repository.ReadAsync(actor.Subject, target, token);
        if (saved.Version != version) throw Changed();
        var bytes = TavernRegexJson.Write(saved.Scripts);
        await access.RequireAccessAsync(actor, token); return bytes;
    }

    public async Task<TavernRegexInspection> InspectAsync(TerminalActor actor, TestTavernRegex command, CancellationToken token)
    {
        await access.RequireAccessAsync(actor, token);
        using var lease = Acquire(actor.Subject);
        if (command.ConversationId == Guid.Empty || command.ConversationVersion < 1 || command.Text is null || command.Context is null)
            throw Invalid();
        var source = await conversations.ReadContextAsync(actor.Subject, command.ConversationId, command.ConversationVersion, token, command.Persona)
            ?? throw new KeyNotFoundException("TAVERN_CHAT_NOT_FOUND");
        var snapshot = source.Regex ?? new(Empty(Guid.Empty), Empty(source.Character.Id));
        if (snapshot.Global.Version != command.GlobalVersion || snapshot.Character.Version != command.CharacterVersion) throw Changed();
        var persona = TavernPersonaBindings.Resolve(source.Personas ?? TavernPersonas.Empty, source.Conversation, command.Persona);
        using var time = times.Capture(command.Time, token);
        var macros = new TavernIdentityMacros(source, persona, token, time: time);
        using var runtime = runtimes.Create(token);
        var result = TavernRegex.Apply(snapshot.Rules, command.Text, command.Context, runtime, (text, escaped) =>
        {
            var expanded = macros.Expand(text, maximumBytes: TavernRegex.MaximumTextBytes, transform: escaped ? TavernRegex.EscapeMacro : null);
            if (TavernIdentityMacros.HasUnresolved(expanded)) throw new InvalidOperationException("TAVERN_REGEX_REQUIRES_MACROS");
            return expanded;
        }, token);
        await access.RequireAccessAsync(actor, token);
        return new(snapshot.Global.Version, snapshot.Character.Version, source.Conversation.Version, result,
            MacroTime: macros.UsedTimeMacro ? time.Snapshot : null);
    }

    public static void Validate(SaveTavernRegexSettings command)
    {
        if (command.ExpectedVersion < 0 || command.Scripts is not { Length: <= MaximumScripts }) throw Invalid();
        TavernRegex.Validate(new(command.Scripts, [], []));
        if (JsonSerializer.SerializeToUtf8Bytes(command.Scripts).Length > MaximumStoredBytes) throw new ArgumentException("TAVERN_REGEX_LIMIT");
        TavernRegexJson.Write(command.Scripts);
    }
    public static ArgumentException Invalid() => new("TAVERN_REGEX_INVALID");
    public static InvalidOperationException Changed(Exception? inner = null) => new("TAVERN_REGEX_CHANGED", inner);

    private static PreviewLease Acquire(string owner)
    {
        lock (PreviewLock)
        {
            if (PreviewOwners.Count >= 4 || !PreviewOwners.Add(owner)) throw new InvalidOperationException("TAVERN_REGEX_BUSY");
            return new(owner);
        }
    }
    private sealed class PreviewLease(string owner) : IDisposable
    {
        private int disposed;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0) return;
            lock (PreviewLock) PreviewOwners.Remove(owner);
        }
    }
}
