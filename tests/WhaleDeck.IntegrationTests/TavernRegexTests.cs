using System.Reflection;
using System.Text.Json;
using WhaleDeck.Application.Services;
using WhaleDeck.Infrastructure;
using WhaleDeck.Infrastructure.Persistence;

namespace WhaleDeck.IntegrationTests;

// These tests execute native 25 ms regex deadlines and whole-attempt limits.
// Keep unrelated integration collection JIT/allocation work out of their timing windows.
[Collection("Tavern regex settings resource budget")]
public sealed class TavernRegexTests
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };

    [Fact]
    public void PlacementModesDepthEditMacrosAndOrderedScopesMatchTheUnmodifiedPinnedFunctions()
    {
        using var fixture = Fixture();
        using var runtime = new TavernRegexRuntimeFactory().Create(CancellationToken.None);
        foreach (var row in fixture.RootElement.GetProperty("cases").EnumerateArray())
        {
            var rules = row.GetProperty("rules").Deserialize<TavernRegexRules>(Json)!;
            var original = JsonSerializer.Serialize(rules);
            string Substitute(string text, bool escaped)
            {
                if (row.TryGetProperty("macros", out var macros))
                    foreach (var value in macros.EnumerateObject())
                        text = text.Replace(value.Name, escaped ? TavernRegex.EscapeMacro(value.Value.GetString()!) : value.Value.GetString(), StringComparison.Ordinal);
                return text;
            }
            var result = TavernRegex.Apply(rules, row.GetProperty("text").GetString()!,
                row.GetProperty("context").Deserialize<TavernRegexContext>(Json)!, runtime, Substitute, CancellationToken.None);
            Assert.True(row.GetProperty("expected").GetString() == result.Text, row.GetRawText() + " actual=" + result.Text);
            Assert.Equal(original, JsonSerializer.Serialize(rules));
        }
    }

    [Fact]
    public void CallbackOffsetAndInputAreNotExposedAsCaptureGroups()
    {
        using var fixture = Fixture(); using var runtime = new TavernRegexRuntimeFactory().Create(CancellationToken.None);
        foreach (var row in fixture.RootElement.GetProperty("reviewedDifferences").EnumerateArray())
            Assert.Equal(row.GetProperty("safeError").GetString(), Assert.Throws<ArgumentException>(() =>
                TavernRegex.Apply(row.GetProperty("rules").Deserialize<TavernRegexRules>(Json)!, row.GetProperty("text").GetString()!,
                    new(5), runtime, Identity, CancellationToken.None)).Message);
    }

    [Fact]
    public void RuntimeUsesEcmaCapturesAndNeverExecutesReplacementText()
    {
        using var runtime = new TavernRegexRuntimeFactory().Create(CancellationToken.None);
        const string code = "globalThis.pwned=1; process.env.SECRET; System.IO.File.ReadAllText('/etc/shadow')";
        var result = TavernRegex.Apply(Rules(Script() with { FindRegex = "/(?<word>seed)/g", ReplaceString = code + "$<word>" }),
            "seed seed", new(5), runtime, Identity, CancellationToken.None);
        Assert.Equal(code + "seed " + code + "seed", result.Text);
        var found = runtime.Matches("/seed/", "seed"); Assert.Single(found!);
        Assert.Equal("seed", Assert.Single(found![0].Captures));
    }

    [Fact]
    public void InvalidPatternsAreDiagnosedAndFollowingRulesStillRun()
    {
        using var runtime = new TavernRegexRuntimeFactory().Create(CancellationToken.None);
        var first = Script() with { FindRegex = "/[/" }; var second = Script() with { Id = "second" };
        var result = TavernRegex.Apply(Rules(first, second), "seed", new(5), runtime, Identity, CancellationToken.None);
        Assert.Equal("next", result.Text); Assert.Equal("invalid-pattern", result.Decisions[0].Status);
        Assert.Equal(1, result.Decisions[1].Matches);
    }

    [Fact]
    public void CancelledAttemptNeverCallsRuntimeOrMacroEnvironment()
    {
        using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
        using var runtime = new ForbiddenRuntime();
        Assert.Throws<OperationCanceledException>(() => TavernRegex.Apply(Rules(Script()), "seed", new(5), runtime,
            (_, _) => throw new InvalidOperationException("Must not substitute"), cancellation.Token));
    }

    [Fact]
    public void OversizedInputAndInvalidConfigurationRejectBeforeRuntime()
    {
        using var runtime = new ForbiddenRuntime();
        Assert.Equal("TAVERN_REGEX_LIMIT", Assert.Throws<ArgumentException>(() =>
            TavernRegex.Apply(Rules(Script()), new string('甲', TavernRegex.MaximumTextBytes / 3 + 1), new(5), runtime, Identity, CancellationToken.None)).Message);
        foreach (var invalid in new[] { Script() with { Placement = [7] }, Script() with { SubstituteRegex = 3 },
            Script() with { MinDepth = -2 }, Script() with { MaxDepth = 10001 } })
            Assert.Equal("TAVERN_REGEX_INVALID", Assert.Throws<ArgumentException>(() =>
                TavernRegex.Apply(Rules(invalid), "seed", new(5), runtime, Identity, CancellationToken.None)).Message);
        Assert.Equal("TAVERN_REGEX_INVALID", Assert.Throws<ArgumentException>(() =>
            TavernRegex.Apply(Rules(Script(), Script()), "seed", new(5), runtime, Identity, CancellationToken.None)).Message);
    }

    [Fact]
    public void OutputExpansionAndManyMatchesAreBounded()
    {
        using var runtime = new TavernRegexRuntimeFactory().Create(CancellationToken.None);
        Assert.Equal("TAVERN_REGEX_LIMIT", Assert.Throws<ArgumentException>(() =>
            TavernRegex.Apply(Rules(Script() with { FindRegex = "/a/g", ReplaceString = new string('x', 600000) }),
                "aa", new(5), runtime, Identity, CancellationToken.None)).Message);
        var failure = Record.Exception(() => runtime.Matches("/(?=a)/g", new string('a', TavernRegex.MaximumMatches + 1)));
        Assert.True(failure is TimeoutException or ArgumentException, failure?.ToString());
    }

    [Fact]
    public void PathologicalRegexTimesOutWithinTheAttemptBudget()
    {
        using var runtime = new TavernRegexRuntimeFactory().Create(CancellationToken.None);
        var elapsed = System.Diagnostics.Stopwatch.StartNew();
        Assert.Throws<TimeoutException>(() => runtime.Matches("/(a+)+$/", new string('a', 50000) + "!"));
        Assert.True(elapsed.Elapsed < TimeSpan.FromSeconds(3));
    }

    [Fact]
    public void ActualIdentityMacroValuesAreEscapedBeforeMatchingAndRawHistoryIsPreserved()
    {
        var source = Source([]);
        var macros = new TavernIdentityMacros(source, null, CancellationToken.None);
        using var runtime = new TavernRegexRuntimeFactory().Create(CancellationToken.None);
        var rule = Script() with { FindRegex = "/{{char}}/g", ReplaceString = "{{user}}:{{match}}", SubstituteRegex = 2 };
        var result = TavernRegex.Apply(Rules(rule), "a+b aaab", new(5), runtime,
            (text, escaped) => macros.Expand(text, transform: escaped ? TavernRegex.EscapeMacro : null), CancellationToken.None);
        Assert.Equal("我:a+b aaab", result.Text); Assert.Equal("a+b", source.Character.Name);
        Assert.Equal("seed {{char}}", source.Messages[0].Text);
    }

    [Fact]
    public void NonUnicodePatternsPreserveUtf16CaptureOffsetsWithoutJsonNormalization()
    {
        using var runtime = new TavernRegexRuntimeFactory().Create(CancellationToken.None);
        var matches = runtime.Matches("/./g", "😀")!;
        Assert.Equal(2, matches.Length); Assert.Equal(0, matches[0].Index); Assert.Equal(1, matches[1].Index);
        Assert.Equal("\ud83d", matches[0].Captures[0]); Assert.Equal("\ude00", matches[1].Captures[0]);
        var result = TavernRegex.Apply(Rules(Script() with { FindRegex = "/./g", ReplaceString = "{{match}}" }),
            "😀", new(5), runtime, Identity, CancellationToken.None);
        Assert.Equal("😀", result.Text);
    }

    [Fact]
    public void SimpleGlobalMatchesDoNotChargeJavascriptCallbacksToTheNativeRegexTimeout()
    {
        using var runtime = new TavernRegexRuntimeFactory().Create(CancellationToken.None);
        var matches = runtime.Matches("/a/g", new string('a', 512))!;
        Assert.Equal(512, matches.Length); Assert.Equal(511, matches[^1].Index);
        var unicode = runtime.Matches("/(?:)/gu", "😀")!;
        Assert.Equal([0, 2], unicode.Select(match => match.Index));
    }

    [Fact]
    public void TimedActivationRecursesBeforeRegexAndAllDestinationsReceiveTransformedContent()
    {
        using var outlet = JsonDocument.Parse("""{"outletName":"slot"}""");
        var entries = Enumerable.Range(0, 8).Select(position => new TavernWorldEntry(position, ["seed"], [], "entry",
            position == 0 ? "recursive-token seed" : "seed {{char}}", Position: position, Depth: 0, Role: 0,
            Source: position == 7 ? outlet.RootElement.Clone() : null)).ToList();
        entries.Add(new(8, ["recursive-token"], [], "recursive", "seed recursive", Position: 0));
        var source = Source(entries.ToArray()); var before = JsonSerializer.Serialize(source);
        using var keyword = new TavernWorldKeywordRuntimeFactory().Create(CancellationToken.None);
        var tokenizer = new TavernTextTokenizer();
        var prepared = TavernWorldActivation.EvaluateTimedConfigured(source, null, 10000, TavernTokenizer.Cl100kBase,
            keyword, tokenizer, CancellationToken.None, random: () => 0);
        Assert.Equal(9, prepared.Activation.Selected.Length);
        using var runtime = new TavernRegexRuntimeFactory().Create(CancellationToken.None);
        var macros = new TavernIdentityMacros(source, null, CancellationToken.None);
        var result = TavernWorldRegex.Build(prepared.Activation, Rules(Script() with { ReplaceString = "out", PromptOnly = true }),
            macros, runtime, CancellationToken.None);
        Assert.Equal(9, result.Decisions.Length);
        var texts = new[] { result.Plan.Before, result.Plan.After }.Concat(result.Plan.AuthorNoteBefore)
            .Concat(result.Plan.AuthorNoteAfter).Concat(result.Plan.Examples.Select(item => item.Content))
            .Concat(result.Plan.DepthEntries.SelectMany(item => item.Entries)).Concat(result.Plan.Outlets.Values.SelectMany(item => item)).ToArray();
        Assert.All(texts, text => { Assert.DoesNotContain("seed", text); Assert.Contains("out", text); });
        Assert.Contains("out recursive", result.Plan.Before);
        Assert.Contains(prepared.Activation.Selected, item => item.Content.Contains("seed recursive", StringComparison.Ordinal));
        Assert.Equal(before, JsonSerializer.Serialize(source)); Assert.False(prepared.Activation.PromptApplied);
        var history = TavernWorldPlacement.InjectHistory([new("history", "user", "seed {{char}}", 4, source.Messages[0].Id)],
            result.Plan, false, "我", "a+b", text => text, tokenizer, TavernTokenizer.Cl100kBase, CancellationToken.None);
        Assert.Equal("seed {{char}}", history[0].Content); Assert.Equal("out a+b", history[1].Content);
        Assert.Equal("out a+b", TavernWorldPlacement.ExpandOutlets("{{outlet::slot}}", result.Plan, CancellationToken.None));
    }

    [Fact]
    public void UnimplementedReplacementMacroRejectsWorldPlanRatherThanProducingAnIncompletePrompt()
    {
        var source = Source([new(0, [], [], "entry", "seed", Constant: true)]);
        using var keyword = new TavernWorldKeywordRuntimeFactory().Create(CancellationToken.None);
        var activation = TavernWorldActivation.EvaluateTimedConfigured(source, null, 10000, TavernTokenizer.Cl100kBase,
            keyword, new TavernTextTokenizer(), CancellationToken.None).Activation;
        using var runtime = new TavernRegexRuntimeFactory().Create(CancellationToken.None);
        Assert.Equal("TAVERN_REGEX_REQUIRES_MACROS", Assert.Throws<InvalidOperationException>(() =>
            TavernWorldRegex.Build(activation, Rules(Script() with { ReplaceString = "{{getvar::missing}}", PromptOnly = true }),
                new(source, null, CancellationToken.None), runtime, CancellationToken.None)).Message);
    }

    private static TavernContextSource Source(TavernWorldEntry[] entries)
    {
        var role = Guid.NewGuid(); var book = Guid.NewGuid();
        return new(new(Guid.NewGuid(), role, "a+b", "chat", 1, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch),
            new(role, 1, "a+b", "", "", "", ""), [new(Guid.NewGuid(), 1, "user", "seed {{char}}")], 0,
            WorldBooks: new([new("global", Guid.Empty, 1, [book])], [new(book, 1, new("book", "", entries), DateTimeOffset.UnixEpoch)],
                new(1, new(Recursive: true, BudgetPercent: 100))));
    }

    private static TavernRegexRules Rules(params TavernRegexScript[] scripts) => new(scripts, [], []);
    private static TavernRegexScript Script() => new("rule", "规则", "/seed/g", "next", [], [5]);
    private static string Identity(string value, bool _) => value;
    private static JsonDocument Fixture() => JsonDocument.Parse(Assembly.GetExecutingAssembly()
        .GetManifestResourceStream("WhaleDeck.IntegrationTests.Fixtures.TavernRegex.upstream.json")!);
    private sealed class ForbiddenRuntime : ITavernRegexRuntime
    {
        public TavernRegexMatch[]? Matches(string expression, string text) => throw new InvalidOperationException("Must not execute");
        public void Dispose() { }
    }
}
