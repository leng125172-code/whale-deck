using System.Text.Json;
using WhaleDeck.Application.Services;
using WhaleDeck.Infrastructure;
using WhaleDeck.Infrastructure.Persistence;

namespace WhaleDeck.IntegrationTests;

// Uses the real bounded time runtime; exclude unrelated collection JIT/allocation work.
[Collection("Tavern regex settings resource budget")]
public sealed class TavernAuthorNoteCompositionTests
{
    [Fact]
    public void ScanPrecedesWorldRegexRoutingAndPersonaIsAddedAfterWorldNoteEntries()
    {
        var token = CancellationToken.None;
        var source = Source(new(4, new("seed {{char}}", 3, 1, 0, 2), true, 3),
            [new(0, ["seed Role"], [], "note hit", "before", Position: 2),
             new(1, ["PERSONA_ONLY"], [], "not yet available", "WRONG", Position: 3),
             new(2, [], [], "after", "after {{char}}", Constant: true, Position: 3)]);
        var persona = new TavernPersona(Guid.NewGuid(), "User", "", "PERSONA_ONLY", "top-author-note", 0, "system");
        source = source with { Personas = new(1, new([persona], persona.Id, persona.Id)) };
        var before = JsonSerializer.Serialize(source);
        using var keywords = new TavernWorldKeywordRuntimeFactory().Create(token);
        var initial = TavernWorldKeywordScan.Evaluate(source, null, keywords, token);
        Assert.Equal("matched", initial.Items[0].Status); Assert.Equal("no-match", initial.Items[1].Status);
        var activation = TavernWorldActivation.EvaluateConfigured(source, null, 8192, TavernTokenizer.Cl100kBase,
            keywords, new TavernTextTokenizer(), token);
        Assert.Equal([0, 2], activation.Selected.Select(item => item.Source.Entry.Uid));
        var rule = new TavernRegexScript("note-world", "world routing", "/before/", "changed {{char}}", [], [5], PromptOnly: true);
        source = source with { Regex = new(new(Guid.Empty, 1, true, [rule]), TavernRegexSettingsService.Empty(source.Character.Id)) };
        using var regex = new TavernRegexRuntimeFactory().Create(token);
        var routed = TavernWorldRegex.BuildConfigured(source, activation, null, regex, token);
        Assert.Equal("PERSONA_ONLY\nchanged Role\nseed {{char}}\nafter Role", routed.AuthorNote!.Injection!.Content);
        Assert.Equal("PERSONA_ONLY\nchanged Role\nseed Role\nafter Role",
            new TavernIdentityMacros(source, persona, token).Expand(routed.AuthorNote.Injection.Content));
        Assert.True(routed.AuthorNote.ShouldAddWorldInfo);
        Assert.Equal(before, JsonSerializer.Serialize(source with { Regex = null }));
    }

    [Fact]
    public void ScanConsentFrequencyAndDepthZeroGateTheAuthorNoteWithoutScanningPersona()
    {
        var token = CancellationToken.None;
        var source = Source(new(1, new("needle", 2), true, 2), [new(0, ["needle"], [], "hit", "body")]);
        using var runtime = new TavernWorldKeywordRuntimeFactory().Create(token);
        foreach (var note in new[] { source.AuthorNote! with { AllowWorldScan = false },
            source.AuthorNote! with { UserMessages = 1 }, source.AuthorNote! with { Draft = new("needle", 0) } })
        {
            var input = source with { AuthorNote = note };
            Assert.Equal("no-match", Assert.Single(TavernWorldKeywordScan.Evaluate(input, null, runtime, token).Items).Status);
            Assert.Empty(TavernWorldActivation.EvaluateConfigured(input, null, 8192, TavernTokenizer.Cl100kBase,
                runtime, new TavernTextTokenizer(), token).Selected);
        }
        var noDepth = source with { WorldBooks = source.WorldBooks! with { ScanSettings = new(1, new(0)) } };
        Assert.Equal("no-match", Assert.Single(TavernWorldKeywordScan.Evaluate(noDepth, null, runtime, token).Items).Status);
        Assert.Empty(TavernWorldActivation.EvaluateConfigured(noDepth, null, 8192, TavernTokenizer.Cl100kBase,
            runtime, new TavernTextTokenizer(), token).Selected);
    }

    [Fact]
    public void AnEmptyDueNoteStillReceivesWorldEntriesBeforeTopPersonaWhileDisabledNotesDoNot()
    {
        var source = Source(new(2, new(""), false, 0), []);
        var world = new TavernWorldPlacementPlan("", "", [], ["world-before"], ["world-after"], [],
            new Dictionary<string, string[]>(), []);
        var persona = new TavernPersona(Guid.NewGuid(), "User", "", "persona", "top-author-note", 0, "system");
        var plan = TavernAuthorNoteComposition.AfterWorldInfo(source, persona, world, CancellationToken.None);
        Assert.Equal("persona\nworld-before\n\nworld-after", plan.Injection!.Content);
        var disabled = source with { AuthorNote = source.AuthorNote! with { Draft = new("", 0) } };
        Assert.Equal("", TavernAuthorNoteComposition.AfterWorldInfo(disabled, persona, world, CancellationToken.None).Injection!.Content);
    }

    [Fact]
    public void MissingOrInvalidTrustedCountsCannotFallBackToFilteredMessages()
    {
        var source = Source(null, []);
        Assert.Null(TavernAuthorNoteComposition.BeforeWorldInfo(source, CancellationToken.None).Injection);
        Assert.Null(TavernAuthorNoteComposition.ScanContent(source, CancellationToken.None));
        foreach (var note in new[] { new TavernAuthorNoteSnapshot(-1, new(), true, 0), new(0, new(), true, -1),
            new(0, new(), true, TavernContext.MaximumMessages + 1) })
            Assert.Throws<ArgumentException>(() => TavernAuthorNoteComposition.BeforeWorldInfo(source with { AuthorNote = note }, CancellationToken.None));
        using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
        Assert.Throws<OperationCanceledException>(() => TavernAuthorNoteComposition.BeforeWorldInfo(source, cancelled.Token));
    }

    [Fact]
    public void UnsupportedScanMacrosRejectActivationAndAreReportedByReadOnlyKeywordInspection()
    {
        var source = Source(new(1, new("{{getvar::pending}}"), true, 0), [new(0, ["keyword"], [], "entry", "body")]);
        using var runtime = new TavernWorldKeywordRuntimeFactory().Create(CancellationToken.None);
        Assert.Equal("requires-macros", Assert.Single(TavernWorldKeywordScan.Evaluate(source, null, runtime, CancellationToken.None).Items).Status);
        Assert.Equal("TAVERN_WORLD_ACTIVATION_REQUIRES_MACROS", Assert.Throws<InvalidOperationException>(() =>
            TavernWorldActivation.EvaluateConfigured(source, null, 8192, TavernTokenizer.Cl100kBase,
                runtime, new TavernTextTokenizer(), CancellationToken.None)).Message);
    }

    [Fact]
    public void PersonaKeepsTheOriginalNoteBudgetWhileWorldAdditionsUseTheirSeparatePlacementBudget()
    {
        var source = Source(new(1, new(new string('n', 65536)), true, 0, new(new string('c', 65535), true, 1)), []);
        var persona = new TavernPersona(Guid.NewGuid(), "User", "", "p", "top-author-note", 0, "system");
        var world = new TavernWorldPlacementPlan("", "", [], [new string('w', 1024 * 1024)], [], [],
            new Dictionary<string, string[]>(), []);
        Assert.Equal("TAVERN_AUTHOR_NOTE_LIMIT", Assert.Throws<ArgumentException>(() =>
            TavernAuthorNoteComposition.AfterWorldInfo(source, persona, world, CancellationToken.None)).Message);
        var bounded = source with { AuthorNote = new(1, new("note"), true, 0) };
        var composed = TavernAuthorNoteComposition.AfterWorldInfo(bounded, persona, world, CancellationToken.None).Injection!.Content;
        Assert.StartsWith("p\nw", composed, StringComparison.Ordinal); Assert.EndsWith("\nnote", composed, StringComparison.Ordinal);
    }

    private static TavernContextSource Source(TavernAuthorNoteSnapshot? note, TavernWorldEntry[] entries)
    {
        var role = Guid.NewGuid(); var chat = Guid.NewGuid(); var now = DateTimeOffset.UnixEpoch;
        var book = new TavernWorldBook(Guid.NewGuid(), 1, new("book", "", entries), now);
        return new(new(chat, role, "Role", "chat", 1, now, now), new(role, 1, "Role", "", "", "", ""), [], 0,
            WorldBooks: new([new("global", Guid.Empty, 1, [book.Id])], [book], new(1, new(2, BudgetPercent: 100))), AuthorNote: note);
    }

    [Fact]
    public void NoteScanningAndFinalCompositionUseTheSameCapturedOperationTime()
    {
        var token = CancellationToken.None;
        var clock = new AuthorNoteClock();
        var source = Source(new(1, new("{{datetimeformat x}}"), true, 0),
            [new(0, ["{{datetimeformat x}}"], [], "same time", "WI {{datetimeformat x}}", Position: 2)]);
        using var keywords = new TavernWorldKeywordRuntimeFactory().Create(token);
        using var regex = new TavernRegexRuntimeFactory().Create(token);
        using var time = new TavernTimeOperations(clock, new TavernTimeFormatterFactory()).Capture(new("UTC", "en"), token);
        var scan = TavernWorldKeywordScan.Evaluate(source, null, keywords, token, time: time);
        Assert.Equal("matched", Assert.Single(scan.Items).Status);
        Assert.Equal(time.Environment, scan.MacroTime);
        var activation = TavernWorldActivation.EvaluateConfigured(source, null, 8192, TavernTokenizer.Cl100kBase,
            keywords, new TavernTextTokenizer(), token, time: time);
        var routed = TavernWorldRegex.BuildConfigured(source, activation, null, regex, token, time);
        var value = time.Environment.Now.ToUnixTimeMilliseconds();
        Assert.Equal($"WI {value}\n{value}", new TavernIdentityMacros(source, null, token, time: time).Expand(routed.AuthorNote!.Injection!.Content));
        Assert.Equal(1, clock.Reads);
    }

    private sealed class AuthorNoteClock : TimeProvider
    {
        public int Reads { get; private set; }
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.FromUnixTimeMilliseconds(1700000000123 + Reads++);
    }
}
