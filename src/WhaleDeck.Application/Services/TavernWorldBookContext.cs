namespace WhaleDeck.Application.Services;

public sealed record TavernWorldBookContextScope(string Scope, Guid? TargetId, long Version, Guid[] BookIds, Guid? PrimaryBookId = null);
public sealed record TavernWorldBookContextSource(TavernWorldBookContextScope[] Scopes, TavernWorldBook[] Books,
    TavernWorldScanSettings? ScanSettings = null);
public sealed record TavernContextWorldBook(Guid Id, long Version, string Name, int Entries, string[] Scopes, bool CharacterPrimary);

public static class TavernWorldBookContext
{
    public static TavernWorldBookContextScope[] EmptyScopes(Guid character, Guid chat, Guid? persona) =>
        [new("global", Guid.Empty, 0, []), new("character", character, 0, []), new("persona", persona, 0, []), new("chat", chat, 0, [])];

    public static TavernContextWorldBook[] Describe(TavernWorldBookContextSource source) =>
        source.Books.Select(book => new TavernContextWorldBook(book.Id, book.Version, book.Draft.Name!, book.Draft.Entries!.Length,
            source.Scopes.Where(scope => scope.BookIds.Contains(book.Id)).Select(scope => scope.Scope).ToArray(),
            source.Scopes.Any(scope => scope.Scope == "character" && scope.PrimaryBookId == book.Id))).ToArray();
}
