using System.Reflection;
using System.Text.Json;
using WhaleDeck.Application.Services;
using WhaleDeck.Infrastructure;
using WhaleDeck.Infrastructure.Persistence;

namespace WhaleDeck.IntegrationTests;

public sealed class TavernWorldSelectionTests
{
    [Fact]
    public void ProbabilityBudgetAndRepeatedPassesMatchThePinnedActualSelectionBlock()
    {
        using var input = JsonDocument.Parse(Assembly.GetExecutingAssembly()
            .GetManifestResourceStream("WhaleDeck.IntegrationTests.Fixtures.TavernWorldSelection.upstream.json")!);
        foreach (var row in input.RootElement.GetProperty("cases").EnumerateArray())
        {
            var samples = new Queue<double>(row.GetProperty("samples").EnumerateArray().Select(value => value.GetDouble()));
            var attempt = new TavernWorldSelectionAttempt(new(row.GetProperty("context").GetInt32(), row.GetProperty("percent").GetDouble(),
                row.GetProperty("cap").GetInt32()), new LengthTokenizer(), CancellationToken.None, () => samples.Dequeue());
            var expected = row.GetProperty("expected"); Assert.Equal(expected.GetProperty("budget").GetInt32(), attempt.TokenBudget);
            var entries = row.GetProperty("entries").EnumerateArray().Select((entry, index) =>
                Candidate(entry.TryGetProperty("uid", out var uid) ? uid.GetInt32() : index, entry.GetProperty("content").GetString()!, entry.Clone(),
                    entry.TryGetProperty("world", out var world) ? world.GetString()! : "b0",
                    entry.TryGetProperty("sticky", out var sticky) && sticky.GetBoolean())).ToArray();
            var expectedPasses = expected.GetProperty("passes").EnumerateArray().ToArray(); var passIndex = 0;
            foreach (var pass in row.GetProperty("passes").EnumerateArray())
            {
                var actual = attempt.RunPass(pass.GetProperty("candidates").EnumerateArray().Select(index => entries[index.GetInt32()]).ToArray(),
                    pass.GetProperty("previous").GetString()!, item => row.TryGetProperty("expansions", out var expansions) &&
                        expansions.TryGetProperty(item.Entry.Content!, out var expansion) ? expansion.GetString()! : item.Entry.Content!);
                var wanted = expectedPasses[passIndex++];
                var active = attempt.Selected.Select(item => (Book(item.Source.Book.Id), item.Source.Entry.Uid, item.Content));
                var expectedActive = wanted.GetProperty("selected").EnumerateArray().Select(item =>
                    (item.GetProperty("book").GetString()!, item.GetProperty("uid").GetInt32(), item.GetProperty("content").GetString()!));
                Assert.True(expectedActive.SequenceEqual(active), row.GetRawText());
                var expectedSuccessful = wanted.GetProperty("successful").EnumerateArray().Select(item =>
                    (item.GetProperty("book").GetString()!, item.GetProperty("uid").GetInt32(), item.GetProperty("content").GetString()!));
                Assert.True(expectedSuccessful.SequenceEqual(actual.SuccessfulCandidates.Select(item =>
                    (Book(item.Source.Book.Id), item.Source.Entry.Uid, item.Content))), row.GetRawText());
                Assert.Equal(wanted.GetProperty("overflowed").GetBoolean(), actual.BudgetOverflowed);
                Assert.Equal(wanted.GetProperty("draws").GetInt32(), actual.RandomDraws);
                var failed = wanted.GetProperty("failed").EnumerateArray().Select(item =>
                    (item.GetProperty("book").GetString()!, item.GetProperty("uid").GetInt32())).ToArray();
                var failedHere = actual.Decisions.Where(item => item.Status == "probability-miss").Select(item => (Book(item.Key.BookId), item.Key.Uid));
                Assert.All(failedHere, item => Assert.Contains(item, failed));
            }
        }
    }

    [Theory]
    [InlineData("{\"useProbability\":true}")]
    [InlineData("{\"useProbability\":true,\"probability\":null}")]
    [InlineData("{\"useProbability\":true,\"probability\":\"50\"}")]
    [InlineData("{\"useProbability\":true,\"probability\":101}")]
    [InlineData("{\"useProbability\":true,\"probability\":-1}")]
    [InlineData("{\"ignoreBudget\":\"true\"}")]
    public void InvalidImportedOptionsFailTheAttemptWithoutPartialSelection(string json)
    {
        using var source = JsonDocument.Parse(json);
        var attempt = new TavernWorldSelectionAttempt(new(100), new LengthTokenizer(), CancellationToken.None);
        var candidates = new[] { Candidate(0, "first"), Candidate(1, "invalid", source.RootElement.Clone()) };
        Assert.Equal("TAVERN_WORLD_SELECTION_INVALID", Assert.Throws<ArgumentException>(() =>
            attempt.RunPass(candidates, "", item => item.Entry.Content!)).Message);
        Assert.Equal("TAVERN_WORLD_SELECTION_FAULTED", Assert.Throws<InvalidOperationException>(() => attempt.Selected).Message);
    }

    [Theory]
    [InlineData(TavernTokenizer.Cl100kBase)]
    [InlineData(TavernTokenizer.O200kBase)]
    public void RealTokenizerAndIdentityExpansionKeepRawContentAndRejectExactBudgetEquality(TavernTokenizer encoding)
    {
        var role = Guid.NewGuid(); var now = DateTimeOffset.UnixEpoch;
        var source = new TavernContextSource(new(Guid.NewGuid(), role, "旅人", "chat", 1, now, now),
            new(role, 1, "旅人", "", "", "", ""), [], 0);
        var macros = new TavernIdentityMacros(source, null, CancellationToken.None);
        var tokenizer = new TavernTextTokenizer();
        var item = Candidate(0, "你好 {{char}}");
        var expanded = macros.Expand(item.Source.Entry.Content!);
        var tokens = tokenizer.Count(expanded + "\n", encoding);
        Assert.True(tokens > 0);
        var fits = new TavernWorldSelectionAttempt(new(100, 100, tokens + 1, encoding), tokenizer, CancellationToken.None);
        Assert.Equal(expanded, Assert.Single(fits.RunPass([item], "", entry => macros.Expand(entry.Entry.Content!)).Selected).Content);
        var exact = new TavernWorldSelectionAttempt(new(100, 100, tokens, encoding), tokenizer, CancellationToken.None);
        Assert.Equal("budget-exceeded", Assert.Single(exact.RunPass([item], "", entry => macros.Expand(entry.Entry.Content!)).Decisions).Status);
        Assert.Empty(exact.Selected); Assert.Equal("你好 {{char}}", item.Source.Entry.Content);
    }

    [Fact]
    public void CancellationAfterOneCandidateCannotPublishThePartialPassOrBeRetried()
    {
        using var cancellation = new CancellationTokenSource();
        var attempt = new TavernWorldSelectionAttempt(new(100, 100), new LengthTokenizer(), cancellation.Token);
        Assert.Throws<OperationCanceledException>(() => attempt.RunPass([Candidate(0, "first"), Candidate(1, "second")], "", item =>
        {
            if (item.Entry.Uid == 1) cancellation.Cancel();
            return item.Entry.Content!;
        }));
        Assert.Throws<InvalidOperationException>(() => attempt.Selected);
        Assert.Throws<InvalidOperationException>(() => attempt.RunPass([], "", _ => ""));
    }

    [Fact]
    public void AccumulatedTokenizationWorkAndExpandedMemoryAreBounded()
    {
        var work = new TavernWorldSelectionAttempt(new(1000000, 100), new LengthTokenizer(), CancellationToken.None);
        var large = new string('x', 1024);
        var candidates = Enumerable.Range(0, 800).Select(index => Candidate(index % 400, large, book: index < 400 ? "b0" : "b1")).ToArray();
        Assert.Equal("TAVERN_WORLD_SELECTION_LIMIT", Assert.Throws<ArgumentException>(() => work.RunPass(candidates, "", item => item.Entry.Content!)).Message);
        using var flags = JsonDocument.Parse("""{"ignoreBudget":true}""");
        var memory = new TavernWorldSelectionAttempt(new(100, 100), new LengthTokenizer(), CancellationToken.None);
        Assert.Equal("TAVERN_WORLD_SELECTION_LIMIT", Assert.Throws<ArgumentException>(() =>
            memory.RunPass([Candidate(0, "", flags.RootElement.Clone())], "", _ => new string('x', 16 * 1024 * 1024))).Message);
    }

    [Theory]
    [InlineData(-0.1)]
    [InlineData(1)]
    [InlineData(double.NaN)]
    public void InvalidRandomValuesCannotBecomeSilentActivations(double sample)
    {
        using var flags = JsonDocument.Parse("""{"useProbability":true,"probability":50}""");
        var attempt = new TavernWorldSelectionAttempt(new(100), new LengthTokenizer(), CancellationToken.None, () => sample);
        Assert.Equal("TAVERN_WORLD_SELECTION_INVALID", Assert.Throws<ArgumentException>(() =>
            attempt.RunPass([Candidate(0, "body", flags.RootElement.Clone())], "", item => item.Entry.Content!)).Message);
    }

    [Fact]
    public void ReusingAnAttemptWithDifferentBookVersionsRejectsTheWholeAttempt()
    {
        var attempt = new TavernWorldSelectionAttempt(new(100, 100), new LengthTokenizer(), CancellationToken.None);
        var first = Candidate(0, "one"); attempt.RunPass([first], "", item => item.Entry.Content!);
        var later = Candidate(1, "two"); later = later with { Source = later.Source with { Book = later.Source.Book with { Version = 2 } } };
        Assert.Equal("TAVERN_WORLDBOOK_CHANGED", Assert.Throws<InvalidOperationException>(() =>
            attempt.RunPass([later], "", item => item.Entry.Content!)).Message);
        Assert.Throws<InvalidOperationException>(() => attempt.Selected);
    }

    [Fact]
    public void ConcurrentPassDoesNotDisturbTheRunningPass()
    {
        var attempt = new TavernWorldSelectionAttempt(new(100, 100), new LengthTokenizer(), CancellationToken.None);
        Exception? passError = null, readError = null;
        // A paused product operation still spends its real two-second budget.
        // Do not hand its release to a potentially starved pool continuation.
        var competitor = new Thread(() =>
        {
            passError = Record.Exception(() => attempt.RunPass([], "", _ => ""));
            readError = Record.Exception(() => attempt.Selected);
        }) { IsBackground = true };
        var result = attempt.RunPass([Candidate(0, "one")], "", item =>
        {
            competitor.Start();
            if (!competitor.Join(TimeSpan.FromSeconds(5))) throw new TimeoutException("Concurrent selection test did not finish.");
            return item.Entry.Content!;
        });
        Assert.Equal("TAVERN_WORLD_SELECTION_BUSY", Assert.IsType<InvalidOperationException>(passError).Message);
        Assert.Equal("TAVERN_WORLD_SELECTION_BUSY", Assert.IsType<InvalidOperationException>(readError).Message);
        Assert.Single(result.Selected);
    }

    [Fact]
    public void DuplicateCandidatesAndOversizedInputCannotPartiallySucceed()
    {
        var item = Candidate(0, "one");
        var duplicate = new TavernWorldSelectionAttempt(new(100, 100), new LengthTokenizer(), CancellationToken.None);
        Assert.Equal("TAVERN_WORLD_SELECTION_INVALID", Assert.Throws<ArgumentException>(() =>
            duplicate.RunPass([item, item], "", source => source.Entry.Content!)).Message);
        var large = new TavernWorldSelectionAttempt(new(100, 100), new LengthTokenizer(), CancellationToken.None);
        Assert.Equal("TAVERN_WORLD_SELECTION_LIMIT", Assert.Throws<ArgumentException>(() =>
            large.RunPass(Enumerable.Range(0, 8193).Select(index => Candidate(index, "")).ToArray(), "", _ => "")).Message);
    }

    [Fact]
    public void BudgetSkippedEntriesStillCountTowardTheAttemptWideCandidateLimit()
    {
        var attempt = new TavernWorldSelectionAttempt(new(1, 100), new LengthTokenizer(), CancellationToken.None);
        var first = attempt.RunPass(Enumerable.Range(0, 5000).Select(index => Candidate(index, "body")).ToArray(), "", item => item.Entry.Content!);
        Assert.True(first.BudgetOverflowed); Assert.Empty(attempt.Selected);
        Assert.Equal(5000, first.SuccessfulCandidates.Length);
        Assert.Equal("TAVERN_WORLD_SELECTION_LIMIT", Assert.Throws<ArgumentException>(() =>
            attempt.RunPass(Enumerable.Range(5000, 4000).Select(index => Candidate(index, "body")).ToArray(), "", _ =>
                throw new InvalidOperationException("Over-limit input must be rejected before expansion"))).Message);
        Assert.Equal("TAVERN_WORLD_SELECTION_FAULTED", Assert.Throws<InvalidOperationException>(() => attempt.Selected).Message);
    }

    [Fact]
    public void CharacterBookAndStandardWorldRoundTripFeedTheSameProbabilityAndBudgetRules()
    {
        using var input = JsonDocument.Parse("""
            {"entries":[{"id":7,"keys":[],"content":"raw body","enabled":true,"constant":true,"insertion_order":100,
              "extensions":{"useProbability":true,"probability":25,"ignore_budget":true,"vendor":"retained"}}]}
            """);
        var draft = TavernCharacterBook.Read(input.RootElement, "private book");
        var stored = TavernWorldBookJson.Read(TavernWorldBookJson.Write(draft), null);
        var entry = Assert.Single(stored.Entries!);
        var book = new TavernWorldBook(Guid.NewGuid(), 1, stored, DateTimeOffset.UnixEpoch);
        var attempt = new TavernWorldSelectionAttempt(new(1, 0), new LengthTokenizer(), CancellationToken.None, () => 0.25);
        var result = attempt.RunPass([new(new(book, entry, "character"))], "", _ => "expanded body");
        Assert.Equal(1, result.TokenBudget); Assert.False(result.BudgetOverflowed); Assert.Equal(1, result.RandomDraws);
        Assert.Equal(7, Assert.Single(result.Selected).Source.Entry.Uid);
        Assert.Equal("expanded body", Assert.Single(result.Selected).Content); Assert.Equal("raw body", entry.Content);
        var extensions = TavernCharacterBook.Write(stored)["entries"]![0]!["extensions"]!;
        Assert.Equal(25, extensions["probability"]!.GetValue<int>());
        Assert.True(extensions["useProbability"]!.GetValue<bool>());
        Assert.True(extensions["ignore_budget"]!.GetValue<bool>());
        Assert.Equal("retained", extensions["vendor"]!.GetValue<string>());
    }

    private sealed class LengthTokenizer : ITavernTextTokenizer
    {
        public int Count(string text, TavernTokenizer encoding) => text.Length;
    }
    private static string Book(Guid id) => id == Guid.Parse("11111111-1111-4111-8111-111111111111") ? "b0" : "b1";
    private static TavernWorldSelectionCandidate Candidate(int uid, string content, JsonElement? flags = null, string book = "b0", bool sticky = false)
    {
        var id = Guid.Parse(book == "b0" ? "11111111-1111-4111-8111-111111111111" : "22222222-2222-4222-8222-222222222222");
        var entry = new TavernWorldEntry(uid, [], [], "entry", content, Constant: true, Source: flags);
        return new(new(new(id, 1, new("book", "", [entry]), DateTimeOffset.UnixEpoch), entry, "global"), sticky);
    }
}
