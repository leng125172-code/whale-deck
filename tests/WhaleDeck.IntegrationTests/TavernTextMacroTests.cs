using System.Reflection;
using System.Text.Json;
using WhaleDeck.Application.Services;

namespace WhaleDeck.IntegrationTests;

public sealed class TavernTextMacroTests
{
    [Fact]
    public void OrderedTextSyntaxMatchesTheActualPinnedLegacyEvaluator()
    {
        using var fixture = JsonDocument.Parse(Assembly.GetExecutingAssembly()
            .GetManifestResourceStream("WhaleDeck.IntegrationTests.Fixtures.TavernTextMacros.upstream.json")!);
        foreach (var row in fixture.RootElement.GetProperty("cases").EnumerateArray())
        {
            var messages = row.TryGetProperty("messages", out var history) ? history.EnumerateArray().Select(message =>
                new TavernHistoryMacroMessage(message.GetProperty("is_user").GetBoolean() ? "user" : "character", message.GetProperty("mes").GetString()!)).ToArray() : [];
            var source = Source(Optional(row, "char", "角色"), Optional(row, "description", ""), messages);
            var persona = new TavernPersona(Guid.NewGuid(), Optional(row, "user", "旅人"), "", "", "prompt", 0, "system");
            var macros = new TavernIdentityMacros(source, persona, CancellationToken.None);
            var escaped = row.TryGetProperty("escape", out var escape) && escape.GetBoolean();
            var actual = macros.Expand(row.GetProperty("text").GetString()!, transform: escaped ? TavernRegex.EscapeMacro : null);
            Assert.True(row.GetProperty("expected").GetString() == actual, row.GetProperty("name").GetString() + ": " + JsonSerializer.Serialize(actual));
        }
        static string Optional(JsonElement row, string name, string fallback) => row.TryGetProperty(name, out var value) ? value.GetString()! : fallback;
    }

    [Theory]
    [InlineData("{{noop}}")]
    [InlineData("{{trim}}")]
    [InlineData("{{reverse:x}}")]
    [InlineData("{{//x}}")]
    public void TextPassesShareTheReplacementLimit(string macro)
    {
        var macros = new TavernIdentityMacros(Source(), null, CancellationToken.None);
        Assert.Equal("TAVERN_MACRO_LIMIT", Assert.Throws<ArgumentException>(() => macros.Expand(string.Concat(Enumerable.Repeat(macro, 4097)))).Message);
    }

    [Fact]
    public void PreAndPostPassesDoNotResetTheSharedBudgetAndTransformedUtf8OutputIsBounded()
    {
        var macros = new TavernIdentityMacros(Source(), null, CancellationToken.None);
        Assert.Equal("TAVERN_MACRO_LIMIT", Assert.Throws<ArgumentException>(() => macros.Expand(
            string.Concat(Enumerable.Repeat("{{noop}}", 2050)) + string.Concat(Enumerable.Repeat("{{//x}}", 2050)))).Message);
        var large = new TavernIdentityMacros(Source(), null, CancellationToken.None);
        Assert.Equal("TAVERN_MACRO_LIMIT", Assert.Throws<ArgumentException>(() => large.Expand("{{reverse:a}}", maximumBytes: 16,
            transform: value => value == "a" ? new string('甲', 10) : value)).Message);
        var exact = new TavernIdentityMacros(Source(), null, CancellationToken.None);
        Assert.Equal("😀甲", exact.Expand("{{reverse:甲😀}}", maximumBytes: 32));
    }

    [Fact]
    public void ReversalUsesUnicodeCodePointsRatherThanGraphemesAndPreservesLoneUtf16Surrogates()
    {
        var macros = new TavernIdentityMacros(Source(), null, CancellationToken.None);
        Assert.Equal("\u0301e", macros.Expand("{{reverse:e\u0301}}"));
        Assert.Equal("b\ud800a", macros.Expand("{{reverse:a\ud800b}}"));
        Assert.Equal("b\udc00a", macros.Expand("{{reverse:a\udc00b}}"));
    }

    [Fact]
    public void LongUnterminatedPrefixesRemainLiteralAndReversalObservesCancellation()
    {
        var macros = new TavernIdentityMacros(Source(), null, CancellationToken.None);
        var malformed = string.Concat(Enumerable.Repeat("{{reverse:x", 100000));
        Assert.Equal(malformed, macros.Expand(malformed));
        using var cancel = new CancellationTokenSource(); var checks = 0;
        var cancellable = new TavernIdentityMacros(Source(), null, cancel.Token);
        Assert.Throws<OperationCanceledException>(() => cancellable.Expand("{{reverse:" + new string('x', 100000) + "}}",
            check: () => { if (++checks == 3) cancel.Cancel(); }));
    }

    private static TavernContextSource Source(string name = "角色", string description = "", TavernHistoryMacroMessage[]? messages = null)
    {
        var now = DateTimeOffset.UtcNow;
        var character = new TavernContextCharacter(Guid.NewGuid(), 1, name, description, "", "", "");
        return new(new(Guid.NewGuid(), character.Id, name, "chat", 1, now, now), character, [], 0,
            HistoryMacros: TavernHistoryMacros.Read(messages ?? [], CancellationToken.None));
    }
}
