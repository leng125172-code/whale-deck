namespace WhaleDeck.Application.Services;

public sealed record TavernWorldSourceEntry(TavernWorldBook Book, TavernWorldEntry Entry, string Scope);

// The scope snapshot has already been authorized and read in one RepeatableRead transaction.
// Shared ordering for inspection and the later activation/budget pipeline; it never reads another owner.
public static class TavernWorldSourceOrder
{
    public static bool IsStrategy(string? value) => value is "evenly" or "character-first" or "global-first";

    public static TavernWorldSourceEntry[] Entries(TavernWorldBookContextSource source, string strategy)
    {
        if (!IsStrategy(strategy)) throw new ArgumentException("TAVERN_WORLD_SCAN_INVALID");
        if (source.Books.Select(book => book.Id).Distinct().Count() != source.Books.Length)
            throw new InvalidOperationException("TAVERN_WORLDBOOK_CHANGED");
        var books = source.Books.ToDictionary(book => book.Id);
        Guid[] Ids(string scope) => source.Scopes.Where(item => item.Scope == scope).SelectMany(item => item.BookIds).Distinct().ToArray();
        var global = Ids("global");
        var chat = Ids("chat").Except(global).ToArray();
        var persona = Ids("persona").Except(global).Except(chat).ToArray();
        var primary = source.Scopes.Where(item => item.Scope == "character" && item.PrimaryBookId.HasValue)
            .Select(item => item.PrimaryBookId!.Value);
        var character = primary.Concat(Ids("character")).Distinct().Except(global).Except(chat).Except(persona).ToArray();
        if (!global.Concat(chat).Concat(persona).Concat(character).ToHashSet().SetEquals(books.Keys))
            throw new InvalidOperationException("TAVERN_WORLDBOOK_CHANGED");
        var globals = Expand(global, "global");
        var characters = Expand(character, "character");
        var rest = strategy switch
        {
            "evenly" => Sort(globals.Concat(characters)),
            "global-first" => Sort(globals).Concat(Sort(characters)),
            _ => Sort(characters).Concat(Sort(globals))
        };
        return Sort(Expand(chat, "chat")).Concat(Sort(Expand(persona, "persona"))).Concat(rest).ToArray();

        IEnumerable<TavernWorldSourceEntry> Expand(IEnumerable<Guid> ids, string scope)
        {
            foreach (var id in ids)
            {
                // Missing/deleted source data is an inconsistent snapshot, never a partial success.
                if (!books.TryGetValue(id, out var book)) throw new InvalidOperationException("TAVERN_WORLDBOOK_CHANGED");
                // Upstream standard-world entries are an integer-keyed object, not editor display order.
                foreach (var entry in book.Draft.Entries!.OrderBy(item => item.Uid)) yield return new(book, entry, scope);
            }
        }
        static IOrderedEnumerable<TavernWorldSourceEntry> Sort(IEnumerable<TavernWorldSourceEntry> entries) =>
            entries.OrderByDescending(item => item.Entry.Order);
    }
}
