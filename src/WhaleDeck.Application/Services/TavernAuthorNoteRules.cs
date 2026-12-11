using System.Text;

namespace WhaleDeck.Application.Services;

public sealed record TavernAuthorNoteDraft(string Content = "", int Interval = 1, int Position = 1, int Depth = 4, int Role = 0);
public sealed record TavernAuthorNoteOverride(string? Content = null, int? Interval = null, int? Position = null,
    int? Depth = null, int? Role = null);
public sealed record TavernCharacterAuthorNote(string Content, bool Enabled = false, int Position = 0);
public sealed record TavernAuthorNoteInjection(string Content, int Position, int Depth, bool ScanForWorldInfo, int Role);
public sealed record TavernAuthorNotePlan(TavernAuthorNoteInjection? Injection, bool ShouldAddWorldInfo,
    int? MessagesUntilInsertion, bool CounterDisabled = false);

// Attempt-local rules over trusted, already authorized facts. The caller must supply the
// full nondeleted user-message count, including excluded/system rows, not prompt history.
// This does not persist defaults, mutate chat metadata or commit a model generation.
public static class TavernAuthorNoteRules
{
    public const string ModuleName = "2_floating_prompt";
    public const int MaximumDepth = 10000;
    public const int MaximumTextBytes = 64 * 1024;
    public const int MaximumCombinedBytes = 128 * 1024;

    public static TavernAuthorNoteDraft ApplyDefaults(TavernAuthorNoteDraft defaults, TavernAuthorNoteOverride? chat,
        CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        Validate(defaults);
        var resolved = new TavernAuthorNoteDraft(chat?.Content ?? defaults.Content, chat?.Interval ?? defaults.Interval,
            chat?.Position ?? defaults.Position, chat?.Depth ?? defaults.Depth, chat?.Role ?? defaults.Role);
        Validate(resolved);
        return resolved;
    }

    public static TavernAuthorNotePlan Build(TavernAuthorNoteDraft draft, int userMessages, bool allowWorldScan = false,
        TavernCharacterAuthorNote? character = null, bool hasChat = true, bool hasCharacter = true,
        string? personaDescription = null, string? personaPosition = null, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        Validate(draft);
        if (userMessages is < 0 or > TavernContext.MaximumMessages) throw Invalid();
        if (character is not null) ValidateCharacter(character);
        if (personaDescription is not null) Text(personaDescription);
        if (!hasChat) return new(null, false, null);

        // Fixed reference: interval one is due even before the first user message.
        var count = draft.Interval == 1 ? 1 : userMessages;
        if (count <= 0 || draft.Interval <= 0)
            return new(new("", -1, MaximumDepth, false, 0), false, null, true);
        var remaining = count >= draft.Interval ? count % draft.Interval : draft.Interval - count;
        var due = remaining == 0;
        var content = due ? draft.Content : "";
        if (due && hasCharacter && character is { Enabled: true })
            content = character.Position switch
            {
                1 => Join(character.Content, content),
                2 => Join(content, character.Content),
                _ => character.Content
            };
        if (due && !string.IsNullOrEmpty(personaDescription))
            content = personaPosition switch
            {
                "top-author-note" => Join(personaDescription, content),
                "bottom-author-note" => Join(content, personaDescription),
                _ => content
            };
        token.ThrowIfCancellationRequested();
        return new(new(content, draft.Position, draft.Depth, allowWorldScan, draft.Role), due, remaining);
    }

    public static void Validate(TavernAuthorNoteDraft draft)
    {
        ArgumentNullException.ThrowIfNull(draft);
        Text(draft.Content);
        if (draft.Interval is < 0 or > MaximumDepth || draft.Position is < 0 or > 2 ||
            draft.Depth is < 0 or > MaximumDepth || draft.Role is < 0 or > 2) throw Invalid();
    }

    public static void ValidateCharacter(TavernCharacterAuthorNote note)
    {
        ArgumentNullException.ThrowIfNull(note);
        Text(note.Content);
        if (note.Position is < 0 or > 2) throw Invalid();
    }

    private static string Join(string before, string after)
    {
        if ((long)Encoding.UTF8.GetByteCount(before) + Encoding.UTF8.GetByteCount(after) + 1 > MaximumCombinedBytes)
            throw new ArgumentException("TAVERN_AUTHOR_NOTE_LIMIT");
        // Keep leading/trailing newlines, including when either note is explicitly empty.
        return before + "\n" + after;
    }

    private static void Text(string text)
    {
        if (text is null || text.Length > MaximumTextBytes || Encoding.UTF8.GetByteCount(text) > MaximumTextBytes ||
            text.Any(value => char.IsControl(value) && value is not ('\r' or '\n' or '\t'))) throw Invalid();
        for (var i = 0; i < text.Length; i++)
        {
            if (!char.IsSurrogate(text[i])) continue;
            if (!char.IsHighSurrogate(text[i]) || i + 1 >= text.Length || !char.IsLowSurrogate(text[++i])) throw Invalid();
        }
    }

    private static ArgumentException Invalid() => new("TAVERN_AUTHOR_NOTE_INVALID");
}
