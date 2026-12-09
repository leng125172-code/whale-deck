using System.Reflection;
using System.Text.Json;
using WhaleDeck.Application.Services;

namespace WhaleDeck.IntegrationTests;

public sealed class TavernWorldSourceOrderTests
{
    [Fact]
    public void AllThreeStrategiesAndOverlappingBindingsMatchThePinnedActualLoreLoadersAndSorter()
    {
        using var input = JsonDocument.Parse(Assembly.GetExecutingAssembly()
            .GetManifestResourceStream("WhaleDeck.IntegrationTests.Fixtures.TavernWorldSourceOrder.upstream.json")!);
        var ids = input.RootElement.GetProperty("books").EnumerateObject().Select((book, index) =>
            (book.Name, Id: Guid.Parse($"00000000-0000-4000-8000-{index + 1:000000000000}")))
            .ToDictionary(item => item.Name, item => item.Id);
        var names = ids.ToDictionary(item => item.Value, item => item.Key);
        var books = input.RootElement.GetProperty("books").EnumerateObject().Select(book =>
            new TavernWorldBook(ids[book.Name], 1, new(book.Name, "", book.Value.GetProperty("entries").EnumerateObject()
                .Select(entry => new TavernWorldEntry(entry.Value.GetProperty("uid").GetInt32(), [], [], "", "",
                    Order: entry.Value.GetProperty("order").GetInt32())).OrderByDescending(entry => entry.Uid).ToArray()), DateTimeOffset.UnixEpoch)).ToArray();
        foreach (var row in input.RootElement.GetProperty("cases").EnumerateArray())
        {
            Guid[] List(string key) => row.GetProperty(key).EnumerateArray().Select(value => ids[value.GetString()!]).ToArray();
            Guid[] Optional(string key) => row.GetProperty(key).ValueKind == JsonValueKind.Null ? [] : [ids[row.GetProperty(key).GetString()!]];
            TavernWorldBookContextScope[] scopes = [new("global", Guid.Empty, 1, List("global")),
                new("character", Guid.NewGuid(), 1, List("characterBooks"), ids[row.GetProperty("characterPrimary").GetString()!]),
                new("chat", Guid.NewGuid(), 1, Optional("chat")), new("persona", Guid.NewGuid(), 1, Optional("persona"))];
            var selected = scopes.SelectMany(scope => scope.BookIds).Distinct().ToHashSet();
            var result = TavernWorldSourceOrder.Entries(new(scopes, books.Where(book => selected.Contains(book.Id)).Reverse().ToArray()), row.GetProperty("strategy").GetString()!);
            var actual = result.Select(item => $"{names[item.Book.Id]}:{item.Entry.Uid}:{item.Scope}");
            var expected = row.GetProperty("expected").EnumerateArray().Select(item =>
                $"{item.GetProperty("book").GetString()}:{item.GetProperty("uid").GetInt32()}:{item.GetProperty("scope").GetString()}");
            Assert.True(expected.SequenceEqual(actual), row.GetRawText());
        }
    }

    [Fact]
    public void MultipleGlobalAndCharacterBooksKeepBindingOrderOnTiesAndPrimaryFirst()
    {
        var books = Enumerable.Range(0, 6).Select(index => new TavernWorldBook(Guid.NewGuid(), 1,
            new("book-" + index, "", [new(1, [], [], "second", "body"), new(0, [], [], "first", "body")]), DateTimeOffset.UnixEpoch)).ToArray();
        TavernWorldBookContextScope[] scopes = [new("global", Guid.Empty, 1, [books[0].Id, books[1].Id]),
            new("character", Guid.NewGuid(), 1, [books[4].Id, books[5].Id, books[3].Id, books[2].Id, books[0].Id], books[3].Id)];
        var result = TavernWorldSourceOrder.Entries(new(scopes, books.Reverse().ToArray()), "character-first");
        Assert.Equal([3, 4, 5, 2, 0, 1], result.Select(item => Array.FindIndex(books, book => book.Id == item.Book.Id)).Distinct());
        Assert.Equal(12, result.Length);
        Assert.All(result.Chunk(2), chunk => Assert.Equal([0, 1], chunk.Select(item => item.Entry.Uid)));
        Assert.Equal([1, 0], books[0].Draft.Entries!.Select(entry => entry.Uid));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("future-strategy")]
    public void UnknownStrategiesCannotSilentlySelectAnotherPolicy(string? strategy)
    {
        Assert.False(TavernWorldSourceOrder.IsStrategy(strategy));
        Assert.Equal("TAVERN_WORLD_SCAN_INVALID", Assert.Throws<ArgumentException>(() =>
            TavernWorldSourceOrder.Entries(new([], []), strategy!)).Message);
    }

    [Fact]
    public void MissingUnboundOrDuplicateBookBodiesRejectTheWholeSnapshot()
    {
        var book = new TavernWorldBook(Guid.NewGuid(), 1, new("book", "", []), DateTimeOffset.UnixEpoch);
        TavernWorldBookContextScope[] scopes = [new("global", Guid.Empty, 1, [book.Id])];
        foreach (var source in new TavernWorldBookContextSource[] { new(scopes, []), new([], [book]), new(scopes, [book, book]) })
            Assert.Equal("TAVERN_WORLDBOOK_CHANGED", Assert.Throws<InvalidOperationException>(() =>
                TavernWorldSourceOrder.Entries(source, "evenly")).Message);
    }

    [Fact]
    public void ExistingPersistedSettingsWithoutTheNewFieldUseThePinnedCharacterFirstDefault()
    {
        var settings = JsonSerializer.Deserialize<TavernWorldScanDraft>("""{"Depth":3,"IncludeNames":false,"CaseSensitive":true,"WholeWords":true}""")!;
        Assert.Equal(new(3, false, true, true, "character-first"), settings);
    }
}
