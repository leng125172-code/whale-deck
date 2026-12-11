using System.Text;

namespace WhaleDeck.Application.Services;

public sealed record TavernSystemPromptText(string Main, string PostHistory);

// Text Completion preparation. Chat Completion continues to use its separate prompt manager.
public static class TavernSystemPromptRules
{
    public static TavernSystemPromptText PrepareText(TavernSystemPromptTemplate template, bool enabled, bool instruct,
        bool preferCharacterMain, bool preferCharacterPostHistory, string characterMain, string characterPostHistory,
        Func<string, string> baseReplace, Func<string, string, string> substitute, CancellationToken token = default)
    {
        var budget = new TavernStoryBudget(token);
        if (template is null || baseReplace is null || substitute is null) throw TavernStoryTemplate.Invalid();
        budget.Text(template.Content, TavernInstructFormatter.MaximumFieldBytes);
        budget.Text(template.PostHistory, TavernInstructFormatter.MaximumFieldBytes);
        budget.Text(characterMain); budget.Text(characterPostHistory);
        if (template.Content.Contains('\0', StringComparison.Ordinal) || template.PostHistory.Contains('\0', StringComparison.Ordinal) ||
            characterMain.Contains('\0', StringComparison.Ordinal) || characterPostHistory.Contains('\0', StringComparison.Ordinal)) throw TavernStoryTemplate.Invalid();
        if ((long)Encoding.UTF8.GetByteCount(template.Content) + Encoding.UTF8.GetByteCount(template.PostHistory) +
            Encoding.UTF8.GetByteCount(characterMain) + Encoding.UTF8.GetByteCount(characterPostHistory) > TavernContext.MaximumBytes)
            throw TavernStoryTemplate.Limit();
        if (!enabled) return new("", "");
        var main = preferCharacterMain && characterMain.Length > 0 ? Expand(characterMain, template.Content) : Base(template.Content);
        // The fixed reference performs this second pass only for Instruct's main prompt.
        if (instruct) main = Expand(main, template.Content);
        var post = preferCharacterPostHistory && characterPostHistory.Length > 0
            ? Expand(characterPostHistory, template.PostHistory) : Base(template.PostHistory);
        if ((long)Encoding.UTF8.GetByteCount(main) + Encoding.UTF8.GetByteCount(post) > TavernContext.MaximumBytes)
            throw TavernStoryTemplate.Limit();
        return new(main, post);

        string Expand(string text, string original)
        {
            budget.Check(); var result = substitute(text, original); budget.Text(result); CheckNul(result); return result;
        }
        string Base(string text)
        {
            budget.Check(); var result = baseReplace(text); budget.Text(result); CheckNul(result); return result;
        }
        static void CheckNul(string text) { if (text.Contains('\0', StringComparison.Ordinal)) throw TavernStoryTemplate.Invalid(); }
    }
}
