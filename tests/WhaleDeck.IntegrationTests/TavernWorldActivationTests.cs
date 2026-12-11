using System.Reflection;
using System.Text.Json;
using WhaleDeck.Application.Services;
using WhaleDeck.Infrastructure;
using WhaleDeck.Infrastructure.Persistence;

namespace WhaleDeck.IntegrationTests;

[Collection("Tavern regex settings resource budget")]
public sealed class TavernWorldActivationTests
{
    [Fact]
    public void CompleteRecursiveAndMinimumScanStatesMatchTheUnchangedPinnedLoop()
    {
        using var fixture = JsonDocument.Parse(Assembly.GetExecutingAssembly()
            .GetManifestResourceStream("WhaleDeck.IntegrationTests.Fixtures.TavernWorldActivation.upstream.json")!);
        using var runtime = new TavernWorldKeywordRuntimeFactory().Create(CancellationToken.None);
        foreach (var row in fixture.RootElement.GetProperty("cases").EnumerateArray())
        {
            int Number(string name, int fallback) => row.TryGetProperty(name, out var value) ? value.GetInt32() : fallback;
            bool Flag(string name) => row.TryGetProperty(name, out var value) && value.GetBoolean();
            var source = Source(row.GetProperty("messages").EnumerateArray().Select(value => value.GetString()!).ToArray(),
                row.GetProperty("entries").EnumerateArray().Select(Entry).ToArray(), Number("depth", 2));
            var samples = new Queue<double>(row.TryGetProperty("samples", out var s) ? s.EnumerateArray().Select(value => value.GetDouble()) : []);
            var result = TavernWorldActivation.Evaluate(source, null,
                new(new(Number("context", 1000), Number("percent", 100), Number("cap", 0), UseGroupScoring: Flag("scoring")),
                    Flag("recursive"), Number("maxSteps", 0), Number("minimum", 0), Number("depthMaximum", 0)), runtime,
                new LengthTokenizer(), CancellationToken.None, random: () => samples.Dequeue());
            var expected = row.GetProperty("expected");
            Assert.True(Values(expected.GetProperty("selected")).SequenceEqual(result.Selected.Select(item => (item.Source.Entry.Uid, item.Content))), row.GetRawText());
            Assert.Equal(expected.GetProperty("budget").GetInt32(), result.TokenBudget);
            Assert.Equal(expected.GetProperty("overflow").GetBoolean(), result.BudgetOverflowed);
            Assert.Equal(expected.GetProperty("minimumSatisfied").GetBoolean(), result.MinimumSatisfied);
            var wanted = expected.GetProperty("passes").EnumerateArray().ToArray();
            Assert.True(wanted.Length == result.Passes.Length, row.GetRawText());
            var selected = new List<(int, string)>();
            for (var index = 0; index < wanted.Length; index++)
            {
                var pass = result.Passes[index]; var want = wanted[index];
                selected.AddRange(pass.Selection.Selected.Select(item => (item.Source.Entry.Uid, item.Content)));
                Assert.True(Values(want.GetProperty("selected")).SequenceEqual(selected), row.GetRawText());
                Assert.True(Values(want.GetProperty("successful")).SequenceEqual(pass.Selection.SuccessfulCandidates.Select(item => (item.Source.Entry.Uid, item.Content))), row.GetRawText());
                Assert.True(want.GetProperty("current").GetInt32() == (int)pass.Current && want.GetProperty("next").GetInt32() == (int)pass.Next &&
                    want.GetProperty("depth").GetInt32() == pass.Depth && want.GetProperty("level").GetInt32() == pass.RecursionDelayLevel, row.GetRawText());
                Assert.Equal(want.GetProperty("draws").GetInt32(), pass.Selection.RandomDraws);
            }
            Assert.False(result.PromptApplied);
        }
        static IEnumerable<(int, string)> Values(JsonElement array) => array.EnumerateArray().Select(value =>
            (value.GetProperty("uid").GetInt32(), value.GetProperty("content").GetString()!));
    }

    [Theory]
    [InlineData(-1, 0, 0)]
    [InlineData(1001, 0, 0)]
    [InlineData(0, -1, 0)]
    [InlineData(0, 8193, 0)]
    [InlineData(0, 0, 1001)]
    [InlineData(1, 1, 0)]
    public void InvalidOrMutuallyExclusiveOptionsRejectBeforeTokenization(int steps, int minimum, int depth)
    {
        using var runtime = new TavernWorldKeywordRuntimeFactory().Create(CancellationToken.None);
        Assert.Equal("TAVERN_WORLD_ACTIVATION_INVALID", Assert.Throws<ArgumentException>(() =>
            TavernWorldActivation.Evaluate(Source([], [Item(0, "body", constant: true)]), null,
                new(new(100), MaximumSteps: steps, MinimumActivations: minimum, MinimumDepthMaximum: depth), runtime,
                new ForbiddenTokenizer(), CancellationToken.None)).Message);
    }

    [Fact]
    public void PositiveTimedConfigurationRequiresAnExplicitSnapshotAndUnknownFactsReject()
    {
        using var runtime = new TavernWorldKeywordRuntimeFactory().Create(CancellationToken.None);
        var source = Source(["seed"], [Item(0, "body", """{"sticky":2}""", constant: true)]);
        Assert.Equal("TAVERN_WORLD_TIMED_SNAPSHOT_REQUIRED", Assert.Throws<InvalidOperationException>(() =>
            TavernWorldActivation.Evaluate(source, null, new(new(100)), runtime, new LengthTokenizer(), CancellationToken.None)).Message);
        var result = TavernWorldActivation.Evaluate(source, null, new(new(100)), runtime, new LengthTokenizer(), CancellationToken.None,
            new Dictionary<TavernWorldEntryKey, TavernWorldTimedFact>());
        Assert.Single(result.Selected);
        Assert.Equal("TAVERN_WORLD_TIMED_SNAPSHOT_INVALID", Assert.Throws<ArgumentException>(() =>
            TavernWorldActivation.Evaluate(source, null, new(new(100)), runtime, new LengthTokenizer(), CancellationToken.None,
                new Dictionary<TavernWorldEntryKey, TavernWorldTimedFact> { [new(Guid.NewGuid(), 9)] = new() })).Message);
    }

    [Fact]
    public void TimedStickyCanBypassRecursionFlagsButDelayStillSuppressesIt()
    {
        using var runtime = new TavernWorldKeywordRuntimeFactory().Create(CancellationToken.None);
        var source = Source([], [Item(0, "body", """{"delayUntilRecursion":3,"excludeRecursion":true}""")]);
        var key = new TavernWorldEntryKey(source.WorldBooks!.Books[0].Id, 0);
        TavernWorldActivationResult Run(bool delayed) => TavernWorldActivation.Evaluate(source, null,
            new(new(100), Recursive: true), runtime, new LengthTokenizer(), CancellationToken.None,
            new Dictionary<TavernWorldEntryKey, TavernWorldTimedFact> { [key] = new(Sticky: true, Delayed: delayed) });
        Assert.Single(Run(false).Selected); Assert.Empty(Run(true).Selected);
    }

    [Fact]
    public void ConfiguredStepLimitStopsNormallyWithoutChangingSavedSources()
    {
        using var runtime = new TavernWorldKeywordRuntimeFactory().Create(CancellationToken.None);
        var source = Source(["seed"], [Item(0, "one", keys: ["seed"]), Item(1, "two", keys: ["one"])]);
        var result = TavernWorldActivation.Evaluate(source, null, new(new(100), Recursive: true, MaximumSteps: 1), runtime,
            new LengthTokenizer(), CancellationToken.None);
        Assert.Equal("maximum-steps", result.StopReason); Assert.Single(result.Passes); Assert.Single(result.Selected);
        Assert.Equal("one", source.WorldBooks!.Books[0].Draft.Entries![0].Content);
    }

    [Fact]
    public void PrivateMacroAndRealTokenizerComposeWithRecursiveWorldSources()
    {
        using var runtime = new TavernWorldKeywordRuntimeFactory().Create(CancellationToken.None);
        var source = Source(["seed"], [Item(0, "你好 {{char}}", keys: ["seed"]), Item(1, "{{char}} waits", keys: ["旅人"])]);
        var result = TavernWorldActivation.Evaluate(source, null,
            new(new(1000, 100, Tokenizer: TavernTokenizer.O200kBase), Recursive: true), runtime,
            new TavernTextTokenizer(), CancellationToken.None);
        Assert.Equal(["你好 旅人", "旅人 waits"], result.Selected.Select(item => item.Content));
        Assert.Equal("你好 {{char}}", source.WorldBooks!.Books[0].Draft.Entries![0].Content); Assert.False(result.PromptApplied);
    }

    [Fact]
    public void UnresolvedMacrosAndUnmappedImportedFiltersCannotBecomeSilentPromptInputs()
    {
        using var runtime = new TavernWorldKeywordRuntimeFactory().Create(CancellationToken.None);
        Assert.Equal("TAVERN_WORLD_ACTIVATION_REQUIRES_MACROS", Assert.Throws<InvalidOperationException>(() =>
            TavernWorldActivation.Evaluate(Source([], [Item(0, "{{getvar::unknown}}", constant: true)]), null,
                new(new(100)), runtime, new LengthTokenizer(), CancellationToken.None)).Message);
        Assert.Equal("TAVERN_WORLD_ACTIVATION_FILTER_UNRESOLVED", Assert.Throws<InvalidOperationException>(() =>
            TavernWorldActivation.Evaluate(Source([], [Item(0, "body", """{"characterFilter":{"names":["foreign"]}}""", constant: true)]), null,
                new(new(100)), runtime, new LengthTokenizer(), CancellationToken.None)).Message);
    }

    [Fact]
    public void InjectedBuffersRespectDepthZeroAndNeverExpandSavedHistory()
    {
        using var runtime = new TavernWorldKeywordRuntimeFactory().Create(CancellationToken.None);
        var source = Source(["{{char}}"], [Item(0, "body", keys: ["旅人"])]);
        TavernWorldActivationResult Run(TavernContextSource input) => TavernWorldActivation.Evaluate(input, null,
            new(new(100)), runtime, new LengthTokenizer(), CancellationToken.None, injections: ["{{char}}"]);
        Assert.Single(Run(source).Selected);
        var zero = source with { WorldBooks = source.WorldBooks! with { ScanSettings = new(1, new(Depth: 0, IncludeNames: false)) } };
        Assert.Empty(Run(zero).Selected); Assert.Equal("{{char}}", Assert.Single(source.Messages).Text);
    }

    [Fact]
    public void CombinedInjectionMemoryIsRejectedBeforeTokenization()
    {
        using var runtime = new TavernWorldKeywordRuntimeFactory().Create(CancellationToken.None);
        var injection = new string('x', 1024 * 1024);
        Assert.Equal("TAVERN_WORLD_ACTIVATION_LIMIT", Assert.Throws<ArgumentException>(() =>
            TavernWorldActivation.Evaluate(Source([], [Item(0, "body", constant: true)]), null, new(new(100)), runtime,
                new ForbiddenTokenizer(), CancellationToken.None, injections: Enumerable.Repeat(injection, 17).ToArray())).Message);
    }

    [Fact]
    public void TokenizationAndMatchingShareOneCumulativeWorkLimit()
    {
        using var runtime = new TavernWorldKeywordRuntimeFactory().Create(CancellationToken.None);
        var text = new string('x', 1024);
        var source = Source([], Enumerable.Range(0, 800).Select(uid => Item(uid, text, constant: true)).ToArray());
        Assert.Equal("TAVERN_WORLD_ACTIVATION_LIMIT", Assert.Throws<ArgumentException>(() =>
            TavernWorldActivation.Evaluate(source, null, new(new(1000000, 100)), runtime, new LengthTokenizer(), CancellationToken.None)).Message);
    }

    [Fact]
    public void CancellationDuringTokenizationReturnsNoResultAndKeepsTheSnapshot()
    {
        using var stop = new CancellationTokenSource();
        using var runtime = new TavernWorldKeywordRuntimeFactory().Create(stop.Token);
        var source = Source([], [Item(0, "raw", constant: true)]);
        Assert.Throws<OperationCanceledException>(() => TavernWorldActivation.Evaluate(source, null, new(new(100)), runtime,
            new CancelTokenizer(stop), stop.Token));
        Assert.Equal("raw", source.WorldBooks!.Books[0].Draft.Entries![0].Content);
    }

    [Fact]
    public void PersistedSettingsDriveRecursionStepLimitsMinimumScanningAndGroupScoring()
    {
        using var runtime = new TavernWorldKeywordRuntimeFactory().Create(CancellationToken.None);
        TavernWorldActivationResult Run(TavernContextSource source, TavernWorldScanDraft draft)
        {
            var result = TavernWorldActivation.EvaluateConfigured(source with
            { WorldBooks = source.WorldBooks! with { ScanSettings = new(7, draft) } }, null, 10000,
                TavernTokenizer.Cl100kBase, runtime, new LengthTokenizer(), CancellationToken.None, random: () => 0);
            Assert.Equal(7L, result.SettingsVersion); return result;
        }
        var recursive = Source(["seed"], [Item(0, "one", keys: ["seed"]), Item(1, "two", keys: ["one"])]);
        Assert.Equal([0], Run(recursive, new()).Selected.Select(item => item.Source.Entry.Uid));
        Assert.Equal([0, 1], Run(recursive, new(Recursive: true)).Selected.Select(item => item.Source.Entry.Uid));
        var limited = Run(recursive, new(Recursive: true, MaximumSteps: 1));
        Assert.Equal([0], limited.Selected.Select(item => item.Source.Entry.Uid)); Assert.Equal("maximum-steps", limited.StopReason);
        var deeper = Source(["unused", "seed"], [Item(0, "found", keys: ["seed"])]);
        Assert.Empty(Run(deeper, new(Depth: 1)).Selected);
        Assert.Equal([0], Run(deeper, new(Depth: 1, MinimumActivations: 1, MinimumDepthMaximum: 3)).Selected.Select(item => item.Source.Entry.Uid));
        var grouped = Source(["seed extra"], [Item(0, "first", """{"group":"g"}""", keys: ["seed"]),
            Item(1, "scored", """{"group":"g"}""", keys: ["seed", "extra"])]);
        Assert.Equal(0, Assert.Single(Run(grouped, new()).Selected).Source.Entry.Uid);
        Assert.Equal(1, Assert.Single(Run(grouped, new(UseGroupScoring: true)).Selected).Source.Entry.Uid);
    }

    private static TavernContextSource Source(string[] newestFirst, TavernWorldEntry[] entries, int depth = 2)
    {
        var role = Guid.Parse("22222222-2222-4222-8222-222222222222"); var book = Guid.Parse("11111111-1111-4111-8111-111111111111");
        return new(new(Guid.NewGuid(), role, "旅人", "chat", 1, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch),
            new(role, 1, "旅人", "", "", "", ""), newestFirst.Reverse().Select((text, index) =>
                new TavernContextMessage(Guid.NewGuid(), index + 1, "user", text)).ToArray(), 0,
            WorldBooks: new([new("global", Guid.Empty, 1, [book])], [new(book, 1, new("book", "", entries), DateTimeOffset.UnixEpoch)],
                new(1, new(Depth: depth, IncludeNames: false))));
    }
    private static TavernWorldEntry Entry(JsonElement row, int uid)
    {
        string[] Keys(string name) => row.TryGetProperty(name, out var value) ? value.EnumerateArray().Select(item => item.GetString()!).ToArray() : [];
        bool Flag(string name) => row.TryGetProperty(name, out var value) && value.GetBoolean();
        return new(uid, Keys("key"), Keys("keysecondary"), "entry", row.GetProperty("content").GetString(),
            Enabled: !Flag("disable"), Constant: Flag("constant"), Selective: !row.TryGetProperty("selective", out var s) || s.GetBoolean(),
            SelectiveLogic: row.TryGetProperty("selectiveLogic", out var logic) ? logic.GetInt32() : 0,
            Order: row.TryGetProperty("order", out var order) ? order.GetInt32() : 100, Source: row.Clone());
    }
    private static TavernWorldEntry Item(int uid, string content, string source = "{}", bool constant = false, string[]? keys = null)
    { using var json = JsonDocument.Parse(source); return new(uid, keys ?? [], [], "entry", content, Constant: constant, Source: json.RootElement.Clone()); }
    private sealed class LengthTokenizer : ITavernTextTokenizer { public int Count(string text, TavernTokenizer tokenizer) => text.Length; }
    private sealed class ForbiddenTokenizer : ITavernTextTokenizer { public int Count(string text, TavernTokenizer tokenizer) => throw new InvalidOperationException("No tokenization"); }
    private sealed class CancelTokenizer(CancellationTokenSource stop) : ITavernTextTokenizer
    { public int Count(string text, TavernTokenizer tokenizer) { stop.Cancel(); return text.Length; } }
}
