using System.Text.Json;
using WhaleDeck.Application.Services;
using WhaleDeck.Infrastructure;
using WhaleDeck.Infrastructure.Persistence;

namespace WhaleDeck.IntegrationTests;

[Collection("Tavern regex settings resource budget")]
public sealed class TavernWorldTimedConfigurationTests
{
    private static readonly Guid Book = Guid.Parse("9ebcafb8-3ae4-4d1a-9d57-932e662e01d0");
    private static readonly Guid Role = Guid.Parse("2bb97d23-1ffa-4083-9dfe-0e5b04a4191b");
    private static readonly Guid Chat = Guid.Parse("a11efbbe-51e6-44d5-a52c-45ce64a70d0f");
    private static readonly TavernWorldEntryKey EntryKey = new(Book, 42);

    [Fact]
    public void JsonbPropertyOrderingPreservesEffectsAndRealEntryChangesStopMatching()
    {
        var source = Source("""{"sticky":2,"vendor":{"a":1,"b":2}}""", ["seed"]);
        var first = TavernWorldTimedEffects.Create(source, CancellationToken.None);
        var state = first.Complete([EntryKey]);
        var later = Source("""{"vendor":{"b":2,"a":1},"sticky":2,"uid":999,"content":"ignored raw duplicate"}""", ["seed", "unrelated"]) with { TimedWorld = new(1, state) };
        Assert.True(TavernWorldTimedEffects.Create(later, CancellationToken.None).Facts[EntryKey].Sticky);
        var changed = later with
        {
            WorldBooks = later.WorldBooks! with
            {
                Books = [later.WorldBooks.Books[0] with
            { Draft = later.WorldBooks.Books[0].Draft with { Entries = [later.WorldBooks.Books[0].Draft.Entries![0] with { Content = "changed" }] } }]
            }
        };
        Assert.False(TavernWorldTimedEffects.Create(changed, CancellationToken.None).Facts[EntryKey].Sticky);
        Assert.False(TavernWorldTimedEffects.Create(later with { TimedWorld = null }, CancellationToken.None).Facts[EntryKey].Sticky);
        Assert.Throws<ArgumentException>(() => TavernWorldTimedEffects.Create(later with { TimedWorld = new(0, state) }, CancellationToken.None));
    }

    [Fact]
    public void ConfiguredActivationConsumesDerivedFactsAndDryRunDoesNotConsumeEffects()
    {
        var source = Source("""{"sticky":2,"cooldown":3}""", ["seed"]);
        using var runtime = new TavernWorldKeywordRuntimeFactory().Create(CancellationToken.None);
        var tokenizer = new TavernTextTokenizer();
        TavernWorldTimedPreparation Run(TavernContextSource input, bool dry = false) => TavernWorldActivation.EvaluateTimedConfigured(input, null,
            10000, TavernTokenizer.Cl100kBase, runtime, tokenizer, CancellationToken.None, random: () => throw new InvalidOperationException("No probability draw"), dryRun: dry);
        var first = Run(source); Assert.Single(first.Activation.Selected); Assert.Equal(0L, first.TimedVersion);
        Assert.Equal(1, Assert.Single(first.NextState.Sticky).Start);
        var later = Source("""{"sticky":2,"cooldown":3}""", ["seed", "unrelated"]) with { TimedWorld = new(1, first.NextState) };
        Assert.Single(Run(later).Activation.Selected);
        var dry = Run(later, true); Assert.Empty(dry.Activation.Selected); Assert.True(dry.DryRun);
        Assert.Equal(JsonSerializer.Serialize(first.NextState), JsonSerializer.Serialize(dry.NextState));
        Assert.False(first.Activation.PromptApplied);
        Assert.NotEqual(first.ContextFingerprint, Run(later).ContextFingerprint);
    }

    [Theory]
    [InlineData("""{"sticky":true}""")]
    [InlineData("""{"cooldown":-1}""")]
    [InlineData("""{"delay":1.5}""")]
    [InlineData("""{"sticky":1000001}""")]
    public void InvalidImportedDurationsAreNotCoercedIntoTrustedFacts(string metadata) =>
        Assert.Throws<ArgumentException>(() => TavernWorldTimedEffects.Create(Source(metadata, ["seed"]), CancellationToken.None));

    [Fact]
    public void TimedPreparationFingerprintDistinguishesMissingEmptyAndChangedIdleHistory()
    {
        var source = Source("{}", ["seed"]);
        var captured = source with { IdleTime = new(Chat, "\"2025-01-01T00:00:00Z\"") };
        string Fingerprint(TavernContextSource value) => TavernWorldTimedActivation.Fingerprint(value, CancellationToken.None);
        Assert.Equal(Fingerprint(captured), Fingerprint(captured with { IdleTime = new(Chat, "\"2025-01-01T00:00:00Z\"") }));
        Assert.Equal(5, new[] { Fingerprint(source), Fingerprint(source with { IdleTime = TavernIdleTimeSnapshot.Empty }),
            Fingerprint(captured), Fingerprint(captured with { IdleTime = captured.IdleTime! with { MessageId = Role } }),
            Fingerprint(captured with { IdleTime = captured.IdleTime! with { SendDateJson = "\"2025-01-02T00:00:00Z\"" } }) }.Distinct().Count());
    }

    [Fact]
    public void DelayUsesIncludedTranscriptLengthAndLegacyDisabledValuesStayDisabled()
    {
        var source = Source("""{"sticky":false,"cooldown":null,"delay":2}""", ["seed"]) with { ExcludedMessages = 99 };
        var first = TavernWorldTimedEffects.Create(source, CancellationToken.None);
        Assert.True(first.Facts[EntryKey].Delayed); Assert.Empty(first.Complete([EntryKey]).Sticky);
        var later = Source("""{"delay":2}""", ["seed", "next"]);
        Assert.False(TavernWorldTimedEffects.Create(later, CancellationToken.None).Facts[EntryKey].Delayed);
    }

    private static TavernContextSource Source(string metadata, string[] messages)
    {
        using var json = JsonDocument.Parse(metadata);
        var entry = new TavernWorldEntry(42, ["seed"], [], "entry", "TIMED_BODY", Source: json.RootElement.Clone());
        return new(new(Chat, Role, "role", "chat", 1, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch),
            new(Role, 1, "role", "", "", "", ""), messages.Select((text, index) => new TavernContextMessage(
                Guid.Parse("00000000-0000-0000-0000-" + (index + 1).ToString("D12", System.Globalization.CultureInfo.InvariantCulture)),
                index + 1, "user", text)).ToArray(), 0,
            WorldBooks: new([new("global", Guid.Empty, 1, [Book])], [new(Book, 1, new("book", "", [entry]), DateTimeOffset.UnixEpoch)], new(1, new(Depth: 1))));
    }
}
