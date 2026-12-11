using System.Reflection;
using System.Text.Json;
using WhaleDeck.Application.Services;
using WhaleDeck.Infrastructure;

namespace WhaleDeck.IntegrationTests;

[Collection("Tavern regex settings resource budget")]
public sealed class TavernWorldGroupTests
{
    [Fact]
    public void GroupsAndScoresMatchTheUnmodifiedPinnedFunctions()
    {
        using var fixture = Fixture();
        foreach (var row in fixture.RootElement.GetProperty("groupCases").EnumerateArray())
        {
            var (candidates, draws, result) = Evaluate(row);
            var expected = row.GetProperty("expected");
            Assert.True(expected.GetProperty("remaining").EnumerateArray().Select(value => value.GetInt32())
                .SequenceEqual(result.Candidates.Select(item => item.Source.Entry.Uid)), row.GetRawText());
            Assert.Equal(expected.GetProperty("draws").GetInt32(), draws());
            Assert.All(result.Candidates, item => Assert.Contains(item, candidates));
        }
        foreach (var row in fixture.RootElement.GetProperty("scoringCases").EnumerateArray())
        {
            string[] Keys(string name) => row.GetProperty(name).EnumerateArray().Select(value => value.GetString()!).ToArray();
            var entry = Item(0, "{}").Source.Entry with
            {
                Keys = Keys("primary"),
                SecondaryKeys = Keys("secondary"),
                SelectiveLogic = row.GetProperty("logic").GetInt32(),
                Selective = false
            };
            var found = Keys("found").ToHashSet(StringComparer.Ordinal);
            Assert.Equal(row.GetProperty("expected").GetInt32(), TavernWorldGroups.Score(entry, found.Contains, () => { }));
        }
    }

    [Fact]
    public void RepeatedRemovalNeverDeletesAnUnrelatedTrailingEntry()
    {
        using var fixture = Fixture();
        foreach (var row in fixture.RootElement.GetProperty("reviewedDifferences").EnumerateArray())
        {
            var (_, draws, result) = Evaluate(row);
            var safe = row.GetProperty("safe").EnumerateArray().Select(value => value.GetInt32()).ToArray();
            Assert.Equal(safe, result.Candidates.Select(item => item.Source.Entry.Uid));
            Assert.False(safe.SequenceEqual(row.GetProperty("expected").GetProperty("remaining").EnumerateArray().Select(value => value.GetInt32())));
            Assert.Equal(row.GetProperty("expected").GetProperty("draws").GetInt32(), draws());
            Assert.Equal(result.Decisions.Length, result.Decisions.Select(item => item.Key).Distinct().Count());
        }
    }

    [Fact]
    public void PrototypePropertyNamesAreOrdinaryPrivateGroupNames()
    {
        var result = TavernWorldGroups.Filter([Item(0, """{"group":"__proto__","groupOverride":true}"""),
            Item(1, """{"group":"__proto__"}"""), Item(2, """{"group":"constructor"}""")], [], false, null,
            () => throw new InvalidOperationException("No random draw expected"), () => { });
        Assert.Equal([0, 2], result.Candidates.Select(item => item.Source.Entry.Uid));
    }

    [Theory]
    [InlineData("{\"group\":3}")]
    [InlineData("{\"groupWeight\":-1}")]
    [InlineData("{\"groupWeight\":10001}")]
    [InlineData("{\"groupWeight\":\"100\"}")]
    [InlineData("{\"groupOverride\":1}")]
    [InlineData("{\"useGroupScoring\":\"true\"}")]
    public void InvalidOptionsFaultTheWholeAttempt(string source)
    {
        var attempt = new TavernWorldSelectionAttempt(new(100), new LengthTokenizer(), CancellationToken.None);
        Assert.Equal("TAVERN_WORLD_GROUP_INVALID", Assert.Throws<ArgumentException>(() =>
            attempt.RunPass([Item(0, source)], "", _ => "body")).Message);
        Assert.Throws<InvalidOperationException>(() => attempt.Selected);
    }

    [Fact]
    public void GroupChoiceRunsBeforeProbabilityAndDoesNotReselectAfterItsWinnerMisses()
    {
        var samples = new Queue<double>([0, 0.99]);
        var attempt = new TavernWorldSelectionAttempt(new(100), new LengthTokenizer(), CancellationToken.None, () => samples.Dequeue());
        var a = Item(0, """{"group":"g","useProbability":true,"probability":1}""");
        var b = Item(1, """{"group":"g","useProbability":true,"probability":100}""");
        var result = attempt.RunPass([a, b], "", _ => throw new InvalidOperationException("Neither candidate may expand"));
        Assert.Empty(result.Selected); Assert.Equal(2, result.RandomDraws);
        Assert.Equal(["group-weight", "probability-miss"], result.Decisions.Select(item => item.Status));
        // The failed first candidate remains excluded; the other may become the singleton in a later pass.
        var next = attempt.RunPass([a, b], "", _ => "later");
        Assert.Equal(1, Assert.Single(next.Selected).Source.Entry.Uid); Assert.Equal(2, next.RandomDraws);
    }

    [Fact]
    public void ASelectedGroupSuppressesLaterCandidatesWithoutDrawingOrExpanding()
    {
        var attempt = new TavernWorldSelectionAttempt(new(100), new LengthTokenizer(), CancellationToken.None);
        Assert.Single(attempt.RunPass([Item(0, """{"group":"g"}""")], "", _ => "body").Selected);
        var later = attempt.RunPass([Item(1, """{"group":"g"}""")], "body\n", _ => throw new InvalidOperationException("No expansion"));
        Assert.Empty(later.Selected); Assert.Equal("group-already-active", Assert.Single(later.Decisions).Status); Assert.Equal(0, later.RandomDraws);
    }

    [Fact]
    public void ScoringNeedsAnAuthoritativeCallbackAndRejectsNegativeResults()
    {
        foreach (var callback in new Func<TavernWorldSourceEntry, int>?[] { null, _ => -1 })
        {
            var attempt = new TavernWorldSelectionAttempt(new(100, UseGroupScoring: true), new LengthTokenizer(), CancellationToken.None);
            Assert.Equal("TAVERN_WORLD_GROUP_INVALID", Assert.Throws<ArgumentException>(() =>
                attempt.RunPass([Item(0, """{"group":"g"}""")], "", _ => "body", callback)).Message);
            Assert.Throws<InvalidOperationException>(() => attempt.Selected);
        }
    }

    [Fact]
    public void CancellationDuringScoringPublishesNothingAndCannotBeRetried()
    {
        using var stop = new CancellationTokenSource();
        var attempt = new TavernWorldSelectionAttempt(new(100, UseGroupScoring: true), new LengthTokenizer(), stop.Token);
        Assert.Throws<OperationCanceledException>(() => attempt.RunPass([Item(0, """{"group":"g"}"""),
            Item(1, """{"group":"g"}""")], "", _ => "body", _ => { stop.Cancel(); return 1; }));
        Assert.Throws<InvalidOperationException>(() => attempt.Selected);
    }

    [Fact]
    public void SameUidInDifferentBooksRemainsDistinctDuringGroupSelection()
    {
        var a = Item(0, """{"group":"g"}""");
        var b = a with { Source = a.Source with { Book = a.Source.Book with { Id = Guid.NewGuid() } } };
        var attempt = new TavernWorldSelectionAttempt(new(100), new LengthTokenizer(), CancellationToken.None, () => 0.9);
        var result = attempt.RunPass([a, b], "", _ => "body");
        Assert.Equal(b.Source.Book.Id, Assert.Single(result.Selected).Source.Book.Id);
        Assert.Equal(a.Source.Book.Id, Assert.Single(result.Decisions, item => item.Status == "group-weight").Key.BookId);
    }

    [Fact]
    public void ScoringUsesActualIdentityExpansionAndEcmaKeywordMatchingBeforeSelection()
    {
        var role = Guid.NewGuid(); var now = DateTimeOffset.UnixEpoch;
        var source = new TavernContextSource(new(Guid.NewGuid(), role, "旅人", "chat", 1, now, now),
            new(role, 1, "旅人", "", "", "", ""), [], 0);
        var macros = new TavernIdentityMacros(source, null, CancellationToken.None);
        using var runtime = new TavernWorldKeywordRuntimeFactory().Create(CancellationToken.None);
        const string text = "旅人 FOX alpha";
        var a = Item(0, """{"group":"g"}""");
        a = a with
        {
            Source = a.Source with
            {
                Entry = a.Source.Entry with
                {
                    Keys = ["{{char}}", "/fox/i"],
                    SecondaryKeys = ["alpha", "beta"],
                    SelectiveLogic = 3,
                    Content = "for {{char}}"
                }
            }
        };
        var b = Item(1, """{"group":"g"}""");
        b = b with { Source = b.Source with { Entry = b.Source.Entry with { Keys = ["missing"], SecondaryKeys = ["{{char}}"] } } };
        int Score(TavernWorldSourceEntry entry) => TavernWorldGroups.Score(entry.Entry,
            key => TavernWorldKeywordScan.MatchKey(text, macros.Expand(key), false, false, runtime), () => { });
        Assert.Equal(2, Score(a.Source)); Assert.Equal(1, Score(b.Source));
        var attempt = new TavernWorldSelectionAttempt(new(100, UseGroupScoring: true), new LengthTokenizer(), CancellationToken.None,
            () => throw new InvalidOperationException("Scoring leaves one candidate, no random draw"));
        var result = attempt.RunPass([a, b], "", item => macros.Expand(item.Entry.Content!), Score);
        Assert.Equal("for 旅人", Assert.Single(result.Selected).Content); Assert.Equal(0, result.RandomDraws);
        Assert.Equal("for {{char}}", a.Source.Entry.Content);
    }

    [Fact]
    public void EmbeddedCharacterBookGroupsRoundTripIntoTheAuthoritativeAttempt()
    {
        using var input = JsonDocument.Parse("""
            {"entries":[
              {"id":0,"keys":[],"content":"winner","enabled":true,"constant":true,"insertion_order":50,
               "extensions":{"group":"g","group_override":true,"group_weight":2.5,"use_group_scoring":false,"vendor":"retained"}},
              {"id":1,"keys":[],"content":"other","enabled":true,"constant":true,"insertion_order":100,
               "extensions":{"group":"g","group_override":false,"group_weight":100,"use_group_scoring":false}}
            ]}
            """);
        var draft = TavernCharacterBook.Read(input.RootElement, "private");
        var stored = TavernWorldBookJson.Read(TavernWorldBookJson.Write(draft), null);
        var book = new TavernWorldBook(Guid.NewGuid(), 1, stored, DateTimeOffset.UnixEpoch);
        var candidates = stored.Entries!.Select(entry => new TavernWorldSelectionCandidate(new(book, entry, "character"))).ToArray();
        var attempt = new TavernWorldSelectionAttempt(new(100), new LengthTokenizer(), CancellationToken.None,
            () => throw new InvalidOperationException("Override prevents a weight draw"));
        Assert.Equal(0, Assert.Single(attempt.RunPass(candidates, "", item => item.Entry.Content!).Selected).Source.Entry.Uid);
        var card = TavernCharacterBook.Write(stored);
        var extensions = card["entries"]![0]!["extensions"]!;
        Assert.Equal("g", extensions["group"]!.GetValue<string>());
        Assert.True(extensions["group_override"]!.GetValue<bool>());
        Assert.Equal(2.5, extensions["group_weight"]!.GetValue<double>());
        Assert.False(extensions["use_group_scoring"]!.GetValue<bool>());
        Assert.Equal("retained", extensions["vendor"]!.GetValue<string>());
    }

    [Fact]
    public void ExpressionAndTotalMembershipWorkAreBounded()
    {
        var longName = Item(0, JsonSerializer.Serialize(new { group = new string('x', 4097) }));
        Assert.Equal("TAVERN_WORLD_SELECTION_LIMIT", Assert.Throws<ArgumentException>(() =>
            TavernWorldGroups.Filter([longName], [], false, null, () => 0, () => { })).Message);
        var group = JsonSerializer.Serialize(new { group = string.Join(',', Enumerable.Repeat("g", 1024)) });
        Assert.Equal("TAVERN_WORLD_SELECTION_LIMIT", Assert.Throws<ArgumentException>(() =>
            TavernWorldGroups.Filter(Enumerable.Range(0, 65).Select(uid => Item(uid, group)).ToArray(), [], false, null, () => 0, () => { })).Message);
    }

    private static JsonDocument Fixture() => JsonDocument.Parse(Assembly.GetExecutingAssembly()
        .GetManifestResourceStream("WhaleDeck.IntegrationTests.Fixtures.TavernWorldGroups.upstream.json")!);
    private static (TavernWorldSelectionCandidate[], Func<int>, TavernWorldGroupResult) Evaluate(JsonElement row)
    {
        var samples = new Queue<double>(row.GetProperty("samples").EnumerateArray().Select(item => item.GetDouble())); var draws = 0;
        var entries = row.GetProperty("entries").EnumerateArray().ToArray();
        var candidates = entries.Select((item, uid) => Item(uid, item.GetRawText(), item.TryGetProperty("sticky", out var s) && s.GetBoolean(),
            item.TryGetProperty("cooldown", out var c) && c.GetBoolean(), item.TryGetProperty("delay", out var d) && d.GetBoolean())).ToArray();
        var prior = row.TryGetProperty("prior", out var p) ? p.EnumerateArray().Select((item, uid) =>
            new TavernWorldSelectedEntry(Item(uid + 100, JsonSerializer.Serialize(new { group = item.GetString() })).Source, "prior")).ToArray() : [];
        var result = TavernWorldGroups.Filter(candidates, prior, row.TryGetProperty("scoring", out var scoring) && scoring.GetBoolean(),
            item => entries[item.Entry.Uid].TryGetProperty("score", out var value) ? value.GetInt32() : 0,
            () => { draws++; return samples.Dequeue(); }, () => { });
        return (candidates, () => draws, result);
    }
    private static TavernWorldSelectionCandidate Item(int uid, string source, bool sticky = false, bool cooldown = false, bool delay = false)
    {
        using var json = JsonDocument.Parse(source);
        var entry = new TavernWorldEntry(uid, [], [], "entry", "raw", Constant: true,
            Order: json.RootElement.TryGetProperty("order", out var order) ? order.GetInt32() : 100, Source: json.RootElement.Clone());
        return new(new(new(Guid.Parse("11111111-1111-4111-8111-111111111111"), 1, new("book", "", [entry]), DateTimeOffset.UnixEpoch), entry, "global"), sticky, cooldown, delay);
    }
    private sealed class LengthTokenizer : ITavernTextTokenizer { public int Count(string text, TavernTokenizer tokenizer) => text.Length; }
}
