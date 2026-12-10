using System.Reflection;
using System.Text.Json;
using WhaleDeck.Application.Services;

namespace WhaleDeck.IntegrationTests;

public sealed class TavernAuthorNoteRulesTests
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    [Fact]
    public void DefaultsFrequencyCharacterCompositionAndPersonaMatchActualPinnedFunctions()
    {
        using var fixture = JsonDocument.Parse(Assembly.GetExecutingAssembly()
            .GetManifestResourceStream("WhaleDeck.IntegrationTests.Fixtures.TavernAuthorNotes.upstream.json")!);
        Assert.Equal("7e8663cd9c184a550b37238218bdd32c6efc68e9", fixture.RootElement.GetProperty("commit").GetString());
        var cases = fixture.RootElement.GetProperty("cases");
        Assert.Equal(1513, cases.GetArrayLength());
        var index = 0;
        foreach (var row in cases.EnumerateArray())
        {
            var input = row.GetProperty("input").Deserialize<OracleInput>(Json)!;
            var expected = row.GetProperty("expected");
            var draft = TavernAuthorNoteRules.ApplyDefaults(input.Defaults, input.Chat);
            Assert.Equal(expected.GetProperty("resolved").Deserialize<TavernAuthorNoteDraft>(Json), draft);
            var actual = TavernAuthorNoteRules.Build(draft, input.UserMessages, input.AllowWorldScan, input.Character,
                input.HasChat, input.HasCharacter, input.PersonaDescription, input.PersonaPosition);
            Assert.True(expected.GetProperty("plan").Deserialize<TavernAuthorNotePlan>(Json) == actual, $"Author note case {index}");
            index++;
        }
    }

    [Fact]
    public void EmptyNoteStillAllowsWorldInformationAndPersonaWhenTheIntervalIsDue()
    {
        var empty = TavernAuthorNoteRules.Build(new(), 0, allowWorldScan: true);
        Assert.True(empty.ShouldAddWorldInfo);
        Assert.Equal(new TavernAuthorNoteInjection("", 1, 4, true, 0), empty.Injection);
        var persona = TavernAuthorNoteRules.Build(new(), 0, personaDescription: "{{user}}", personaPosition: "top-author-note");
        Assert.Equal("{{user}}\n", persona.Injection!.Content);
        Assert.Equal(0, persona.MessagesUntilInsertion);
        var disabled = TavernAuthorNoteRules.Build(new(Interval: 0), 5, allowWorldScan: true,
            character: new("ignored", true), personaDescription: "ignored", personaPosition: "top-author-note");
        Assert.False(disabled.ShouldAddWorldInfo);
        Assert.True(disabled.CounterDisabled);
        Assert.Equal(new TavernAuthorNoteInjection("", -1, 10000, false, 0), disabled.Injection);
    }

    [Fact]
    public void ExplicitEmptyZeroAndNullDefaultsAreDistinctWithoutMutatingInputs()
    {
        var defaults = new TavernAuthorNoteDraft("default", 3, 2, 4, 2);
        var before = JsonSerializer.Serialize(defaults);
        Assert.Equal(defaults, TavernAuthorNoteRules.ApplyDefaults(defaults, new()));
        Assert.Equal(new("", 0, 0, 0, 0), TavernAuthorNoteRules.ApplyDefaults(defaults, new("", 0, 0, 0, 0)));
        Assert.Equal(before, JsonSerializer.Serialize(defaults));
        var group = TavernAuthorNoteRules.Build(new("chat"), 0, character: new("role", true), hasCharacter: false);
        Assert.Equal("chat", group.Injection!.Content);
        Assert.Null(TavernAuthorNoteRules.Build(new("chat"), 0, hasChat: false).Injection);
    }

    [Theory]
    [InlineData(-1, 1, 4, 0)]
    [InlineData(10001, 1, 4, 0)]
    [InlineData(1, -1, 4, 0)]
    [InlineData(1, 3, 4, 0)]
    [InlineData(1, 1, -1, 0)]
    [InlineData(1, 1, 10001, 0)]
    [InlineData(1, 1, 4, -1)]
    [InlineData(1, 1, 4, 3)]
    public void RejectsInvalidTypedConfiguration(int interval, int position, int depth, int role) =>
        Assert.Throws<ArgumentException>(() => TavernAuthorNoteRules.Build(new("", interval, position, depth, role), 1));

    [Fact]
    public void RejectsInvalidFactsAndTextBeforeComposingAndPreservesLiteralMacros()
    {
        Assert.Throws<ArgumentException>(() => TavernAuthorNoteRules.Build(new(), -1));
        Assert.Throws<ArgumentException>(() => TavernAuthorNoteRules.Build(new(), 10001));
        Assert.Throws<ArgumentException>(() => TavernAuthorNoteRules.Build(new(), 1, character: new("", true, 3)));
        foreach (var text in new[] { "\0", "\ud800", "\udc00", new string('中', 22000) })
            Assert.Throws<ArgumentException>(() => TavernAuthorNoteRules.Build(new(text), 1));
        Assert.Equal("\t🦊\r\n{{char}}", TavernAuthorNoteRules.Build(new("\t🦊\r\n{{char}}"), 1).Injection!.Content);
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        Assert.Throws<OperationCanceledException>(() => TavernAuthorNoteRules.Build(new(), 0, token: canceled.Token));
        Assert.Throws<OperationCanceledException>(() => TavernAuthorNoteRules.ApplyDefaults(new(), null, canceled.Token));
    }

    [Fact]
    public void ChecksCombinedUtf8BudgetBeforeAllocatingCharacterAndPersonaCombinations()
    {
        var maximum = new string('a', TavernAuthorNoteRules.MaximumTextBytes);
        var draft = new TavernAuthorNoteDraft(maximum);
        var error = Assert.Throws<ArgumentException>(() => TavernAuthorNoteRules.Build(draft, 1, character: new(maximum, true, 1)));
        Assert.Equal("TAVERN_AUTHOR_NOTE_LIMIT", error.Message);
        var exact = TavernAuthorNoteRules.Build(new(maximum[..^1]), 1, character: new(maximum, true, 1));
        Assert.Equal(TavernAuthorNoteRules.MaximumCombinedBytes, exact.Injection!.Content.Length);
        Assert.Throws<ArgumentException>(() => TavernAuthorNoteRules.Build(new(maximum[..^1]), 1,
            character: new(maximum, true, 1), personaDescription: "x", personaPosition: "bottom-author-note"));
    }

    private sealed record OracleInput(TavernAuthorNoteDraft Defaults, TavernAuthorNoteOverride? Chat, int UserMessages,
        bool AllowWorldScan, TavernCharacterAuthorNote? Character, bool HasChat, bool HasCharacter,
        string? PersonaDescription, string? PersonaPosition);
}
