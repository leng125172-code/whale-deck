namespace WhaleDeck.Application.Services;

// Example block parsing/insertion, before provider-specific speaker/message serialization.
public static class TavernWorldExamples
{
    public static string[] Parse(string text, bool chatCompletion, bool instruct, string exampleSeparator,
        Func<string, string> substitute, CancellationToken token)
    {
        var budget = new TavernWorldPromptBudget(token);
        return Parse(text, chatCompletion, instruct, exampleSeparator, substitute, budget);
    }

    public static string[] Apply(string[] existingBlocks, TavernWorldPlacementPlan plan, bool chatCompletion, bool instruct,
        string exampleSeparator, Func<string, string> baseChatReplace, Func<string, string> substitute, CancellationToken token)
    {
        var budget = new TavernWorldPromptBudget(token);
        if (existingBlocks.Length > 8192 || plan.Examples.Length > 8192) throw TavernWorldPromptBudget.Limit();
        var result = existingBlocks.ToList();
        foreach (var block in existingBlocks) budget.Charge(block);
        foreach (var item in plan.Examples)
        {
            budget.Check(); if (item.Content.Length == 0) continue;
            budget.Charge(item.Content);
            var replaced = baseChatReplace(item.Content) ?? throw TavernWorldPromptBudget.Invalid(); budget.Charge(replaced);
            var blocks = Parse(replaced, chatCompletion, instruct, exampleSeparator, substitute, budget);
            if (result.Count + blocks.Length > 8192) throw TavernWorldPromptBudget.Limit();
            if (item.Before) result.InsertRange(0, blocks); else result.AddRange(blocks);
        }
        _ = budget.Join(result, ""); budget.Check(); return result.ToArray();
    }

    private static string[] Parse(string text, bool chatCompletion, bool instruct, string exampleSeparator,
        Func<string, string> substitute, TavernWorldPromptBudget budget)
    {
        budget.Charge(text);
        if (text.Length == 0 || text == "<START>") return [];
        if (!text.StartsWith("<START>", StringComparison.Ordinal)) text = budget.Join(["<START>\n", TavernWorldKeywordScan.Trim(text)], "");
        budget.Charge(exampleSeparator);
        var separator = exampleSeparator.Length == 0 ? "" : budget.Join([substitute(exampleSeparator) ?? throw TavernWorldPromptBudget.Invalid(), "\n"], "");
        var heading = chatCompletion || instruct ? "<START>\n" : separator;
        var positions = new List<int>();
        for (var index = TavernWorldPlacement.FindAscii(text, "<START>", 0); index >= 0;
            index = TavernWorldPlacement.FindAscii(text, "<START>", index + 7))
        {
            budget.Check(); positions.Add(index); if (positions.Count > 8192) throw TavernWorldPromptBudget.Limit();
        }
        var blocks = new List<string>(); long retained = 0;
        for (var index = 0; index < positions.Count; index++)
        {
            var start = positions[index] + 7; var end = index + 1 < positions.Count ? positions[index + 1] : text.Length;
            var block = budget.Join([heading, TavernWorldKeywordScan.Trim(text[start..end]), "\n"], "");
            retained += System.Text.Encoding.UTF8.GetByteCount(block);
            if (retained > TavernContext.MaximumBytes) throw TavernWorldPromptBudget.Limit();
            blocks.Add(block);
        }
        budget.Check(); return blocks.ToArray();
    }
}
