using System.Text;
using System.Text.Json;
using WhaleDeck.Application.Models;

namespace WhaleDeck.Application.Services;

public sealed record TavernPromptModule(Guid Id, string? Name, string? Content, string? Role,
    int Depth, bool Enabled, string[]? Triggers);
public sealed record TavernPromptDraft(string? Main, string? Auxiliary, string? PostHistory, TavernPromptModule[]? Modules,
    bool PreferCharacterMain = false, bool PreferCharacterPostHistory = false);
public sealed record TavernPromptSettings(long Version, TavernPromptDraft Draft);
public sealed record SaveTavernPrompts(long ExpectedVersion, TavernPromptDraft? Draft);

public interface ITavernPromptRepository
{
    Task<TavernPromptSettings> ReadAsync(string owner, CancellationToken token);
    Task<TavernPromptSettings> SaveAsync(TerminalActor actor, SaveTavernPrompts command,
        DateTimeOffset now, Func<CancellationToken, Task> authorize, CancellationToken token);
}

public sealed class TavernPrompts(TavernCharacters access, ITavernPromptRepository repository, TimeProvider time)
{
    public const int MaximumBytes = 128 * 1024;
    public const int MaximumStoredBytes = 2 * MaximumBytes;
    public static TavernPromptSettings Empty => new(0, new("", "", "", []));
    public static bool IsMode(string? mode) => mode is "normal" or "continue" or "impersonate" or "swipe" or "regenerate" or "quiet";

    public async Task<TavernPromptSettings> ReadAsync(TerminalActor actor, CancellationToken token)
    {
        await access.RequireAccessAsync(actor, token);
        var result = await repository.ReadAsync(actor.Subject, token);
        await access.RequireAccessAsync(actor, token);
        return result;
    }

    public async Task<TavernPromptSettings> SaveAsync(TerminalActor actor, SaveTavernPrompts command, CancellationToken token)
    {
        await access.RequireAccessAsync(actor, token);
        if (command.ExpectedVersion is < 0 or long.MaxValue) throw Invalid();
        var frozen = command with { Draft = Freeze(command.Draft) };
        var result = await repository.SaveAsync(actor, frozen, time.GetUtcNow(),
            cancellation => access.RequireAccessAsync(actor, cancellation), token);
        await access.RequireAccessAsync(actor, token);
        return result;
    }

    public static void Validate(TavernPromptDraft draft)
    {
        if (draft is null) throw Invalid();
        Text(draft.Main); Text(draft.Auxiliary); Text(draft.PostHistory);
        if (draft.Modules is not { Length: <= 64 } modules) throw Invalid();
        var ids = new HashSet<Guid>();
        foreach (var module in modules)
        {
            if (module is null || module.Id == Guid.Empty || !ids.Add(module.Id) ||
                string.IsNullOrWhiteSpace(module.Name) || module.Name.Length > 120 ||
                module.Role is not ("system" or "user" or "assistant") || module.Depth is < 0 or > 10000 ||
                module.Triggers is not { Length: > 0 and <= 6 } triggers ||
                triggers.Distinct(StringComparer.Ordinal).Count() != triggers.Length || triggers.Any(mode => !IsMode(mode)))
                throw Invalid();
            Text(module.Name); Text(module.Content);
        }
        if (Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(draft)) > MaximumBytes) throw Invalid();

        static void Text(string? text)
        {
            if (text is null || text.Length > 16000 || text.Any(value => char.IsControl(value) && value is not ('\r' or '\n' or '\t')) ||
                !ValidUnicode(text)) throw Invalid();
        }
    }

    public static TavernPromptDraft Freeze(TavernPromptDraft? draft)
    {
        if (draft?.Modules is not { Length: <= 64 } modules ||
            modules.Any(module => module is null || module.Triggers is not { Length: > 0 and <= 6 })) throw Invalid();
        var frozen = draft with { Modules = modules.Select(module => module with { Triggers = module.Triggers!.ToArray() }).ToArray() };
        Validate(frozen);
        return frozen;
    }

    private static bool ValidUnicode(string text)
    {
        for (var i = 0; i < text.Length; i++)
        {
            if (!char.IsSurrogate(text[i])) continue;
            if (!char.IsHighSurrogate(text[i]) || i + 1 >= text.Length || !char.IsLowSurrogate(text[++i])) return false;
        }
        return true;
    }

    private static ArgumentException Invalid() => new("TAVERN_PROMPT_INVALID");
}
