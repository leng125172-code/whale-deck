namespace WhaleDeck.Application.Services;

public sealed record TavernWorldRegexDecision(TavernWorldEntryKey Key, TavernRegexDecision[] Rules);
public sealed record TavernWorldRegexPlacement(TavernWorldPlacementPlan Plan, TavernWorldRegexDecision[] Decisions,
    TavernAuthorNotePlan? AuthorNote = null);

// Post-selection transformation: recursion and activation budgets see the pre-regex expanded
// content, while all eight routed destinations receive the transformed text. No persistence here.
public static class TavernWorldRegex
{
    public static TavernWorldRegexPlacement BuildConfigured(TavernContextSource source, TavernWorldActivationResult activation,
        TavernPersonaSelection? selection, ITavernRegexRuntime runtime, CancellationToken token, TavernTimeOperation? time = null)
    {
        var snapshot = source.Regex ?? new(TavernRegexSettingsService.Empty(Guid.Empty), TavernRegexSettingsService.Empty(source.Character.Id));
        var persona = TavernPersonaBindings.Resolve(source.Personas ?? TavernPersonas.Empty, source.Conversation, selection);
        var result = Build(activation, snapshot.Rules, new(source, persona, token, time: time), runtime, token);
        return result with { AuthorNote = TavernAuthorNoteComposition.AfterWorldInfo(source, persona, result.Plan, token) };
    }

    public static TavernWorldRegexPlacement Build(TavernWorldActivationResult activation, TavernRegexRules rules,
        TavernIdentityMacros macros, ITavernRegexRuntime runtime, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        TavernRegex.Validate(rules);
        var decisions = new List<TavernWorldRegexDecision>();
        var plan = TavernWorldPlacement.Build(activation, (entry, context) =>
        {
            var result = TavernRegex.Apply(rules, entry.Content, new(5, IsPrompt: true, Depth: context.Depth), runtime,
                (text, escaped) =>
                {
                    var expanded = macros.Expand(text, maximumBytes: TavernRegex.MaximumTextBytes,
                        transform: escaped ? TavernRegex.EscapeMacro : null);
                    if (TavernIdentityMacros.HasUnresolved(expanded))
                        throw new InvalidOperationException("TAVERN_REGEX_REQUIRES_MACROS");
                    return expanded;
                }, token);
            decisions.Add(new(new(entry.Source.Book.Id, entry.Source.Entry.Uid), result.Decisions));
            return result.Text;
        }, token);
        return new(plan, decisions.ToArray());
    }
}
