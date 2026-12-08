using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.ML.Tokenizers;
using WhaleDeck.Application.Services;

namespace WhaleDeck.Infrastructure.Persistence;

public sealed partial class TavernCharacterRepository
{
    private static readonly Lazy<Tokenizer> Cl100k = new(() => TiktokenTokenizer.CreateForEncoding("cl100k_base"));
    private static readonly Lazy<Tokenizer> O200k = new(() => TiktokenTokenizer.CreateForEncoding("o200k_base"));

    private sealed record TokenSource(Guid Id, long Version, TavernCharacterDraft Draft);

    public async Task<TavernCharacterTokenStatistics> TokenStatisticsAsync(string owner, Guid id, TavernTokenizer tokenizer,
        CancellationToken token)
    {
        var source = await TokenSources(Visible(owner).AsNoTracking().Where(row => row.Id == id)).SingleOrDefaultAsync(token)
            ?? throw new KeyNotFoundException("TAVERN_CHARACTER_NOT_FOUND");
        return Measure(source.Draft, tokenizer);
    }

    private async Task BackfillTokenCountsAsync(string owner, CancellationToken token)
    {
        var pending = Visible(owner).Where(row => row.Cl100kTokens == null);
        while (true)
        {
            var batch = await TokenSources(pending.AsNoTracking().OrderBy(row => row.Id).Take(32)).ToArrayAsync(token);
            if (batch.Length == 0) return;
            foreach (var entry in batch)
            {
                token.ThrowIfCancellationRequested();
                var cl = Measure(entry.Draft, TavernTokenizer.Cl100kBase).Total;
                var o = Measure(entry.Draft, TavernTokenizer.O200kBase).Total;
                await pending.Where(row => row.Id == entry.Id && row.Version == entry.Version)
                    .ExecuteUpdateAsync(set => set.SetProperty(row => row.Cl100kTokens, cl)
                        .SetProperty(row => row.O200kTokens, o), token);
            }
        }
    }

    private static void SetTokenCounts(TavernCharacterRecord row, TavernCharacterDraft draft)
    {
        row.Cl100kTokens = Measure(draft, TavernTokenizer.Cl100kBase).Total;
        row.O200kTokens = Measure(draft, TavernTokenizer.O200kBase).Total;
    }

    private static TavernCharacterTokenStatistics Measure(TavernCharacterDraft draft, TavernTokenizer requested)
    {
        var (name, tokenizer) = requested == TavernTokenizer.Cl100kBase
            ? ("cl100k_base", Cl100k.Value) : ("o200k_base", O200k.Value);
        int Count(string? text) => string.IsNullOrEmpty(text) ? 0 : tokenizer.CountTokens(text);
        return new(name, Count(draft.Name) + Count(draft.Description) + Count(draft.Personality) + Count(draft.Scenario),
            Count(draft.Greeting), (draft.AlternateGreetings ?? []).Sum(Count), Count(draft.ExampleDialogue));
    }

    private static IQueryable<TokenSource> TokenSources(IQueryable<TavernCharacterRecord> rows) =>
        rows.Select(row => new TokenSource(row.Id, row.Version, new TavernCharacterDraft(row.Name, row.Description, row.Personality,
            row.Scenario, row.Greeting, row.AlternateGreetings, row.ExampleDialogue, null)));

    private static Expression<Func<TavernCharacterRecord, int?>> TokenOrder(TavernTokenizer tokenizer) =>
        tokenizer == TavernTokenizer.Cl100kBase ? row => row.Cl100kTokens : row => row.O200kTokens;
}
