using System.Text;

namespace WhaleDeck.Application.Services;

// Captured with chat, complete nondeleted history and current owner settings in one RR read.
// A missing snapshot means no authority to infer frequency from a filtered message list.
public sealed record TavernAuthorNoteSnapshot(long SettingsVersion, TavernAuthorNoteDraft Draft,
    bool AllowWorldScan, int UserMessages, TavernCharacterAuthorNote? Character = null, long CharacterSettingsVersion = 0);
public sealed record TavernAuthorNoteInspection(long SettingsVersion, int UserMessages, int? MessagesUntilInsertion,
    bool CounterDisabled, int Position, int Depth, int Role, bool AllowWorldScan, int Interval,
    long CharacterSettingsVersion = 0, bool CharacterEnabled = false);

public static class TavernAuthorNoteComposition
{
    public static TavernAuthorNotePlan BeforeWorldInfo(TavernContextSource source, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (source.AuthorNote is not { } note) return new(null, false, null);
        if (note.SettingsVersion < 0 || note.CharacterSettingsVersion < 0) throw new ArgumentException("TAVERN_AUTHOR_NOTE_INVALID");
        return TavernAuthorNoteRules.Build(note.Draft, note.UserMessages, note.AllowWorldScan, note.Character, token: token);
    }

    // The fixed source scans the pre-world note. Persona top/bottom is appended only later.
    public static string? ScanContent(TavernContextSource source, CancellationToken token) =>
        BeforeWorldInfo(source, token).Injection is { ScanForWorldInfo: true, Content.Length: > 0 } note ? note.Content : null;

    public static TavernAuthorNotePlan AfterWorldInfo(TavernContextSource source, TavernPersona? persona,
        TavernWorldPlacementPlan? world, CancellationToken token)
    {
        var plan = BeforeWorldInfo(source, token);
        if (plan.Injection is not { } injection || !plan.ShouldAddWorldInfo) return plan;
        var addPersona = !string.IsNullOrEmpty(persona?.Description) && persona.Position is "top-author-note" or "bottom-author-note";
        if (addPersona)
        {
            TavernAuthorNoteRules.Validate(new(persona!.Description!));
            // Keep the validated note/character/Persona budget. World text has its own
            // cumulative placement limit; it must not relax the original-note limit.
            if ((long)Encoding.UTF8.GetByteCount(injection.Content) + Encoding.UTF8.GetByteCount(persona.Description!) + 1 >
                TavernAuthorNoteRules.MaximumCombinedBytes) throw new ArgumentException("TAVERN_AUTHOR_NOTE_LIMIT");
        }
        var content = world is null ? injection.Content :
            TavernWorldPlacement.ApplyAuthorNote(injection.Content, true, world, token);
        if (addPersona)
        {
            var budget = new TavernWorldPromptBudget(token);
            content = persona!.Position == "top-author-note" ?
                budget.Join([persona.Description!, content], "\n") : budget.Join([content, persona.Description!], "\n");
        }
        token.ThrowIfCancellationRequested();
        return plan with { Injection = injection with { Content = content } };
    }

    public static TavernAuthorNoteInspection? Describe(TavernContextSource source, TavernAuthorNotePlan plan) =>
        source.AuthorNote is not { } note ? null : new(note.SettingsVersion, note.UserMessages, plan.MessagesUntilInsertion,
            plan.CounterDisabled, note.Draft.Position, note.Draft.Depth, note.Draft.Role, note.AllowWorldScan, note.Draft.Interval,
            note.CharacterSettingsVersion, note.Character?.Enabled ?? false);
}
