using System.Reflection;
using System.Text.Json;
using WhaleDeck.Application.Services;

namespace WhaleDeck.IntegrationTests;

public sealed class TavernChoiceMacroTests
{
    [Fact]
    public void ChoicesMatchActualPinnedEvaluatorNumericSeedrandomAndUtf16Hash()
    {
        using var fixture = JsonDocument.Parse(Assembly.GetExecutingAssembly()
            .GetManifestResourceStream("WhaleDeck.IntegrationTests.Fixtures.TavernChoiceMacros.upstream.json")!);
        var rows = fixture.RootElement.GetProperty("cases").EnumerateArray().ToArray();
        foreach (var row in rows)
        {
            var header = row.TryGetProperty("header", out var metadata) ? metadata.GetRawText() : null;
            var seed = TavernChoiceMacros.ResolveSeed(row.GetProperty("origin").GetGuid(), header);
            Assert.Equal(row.GetProperty("seed").GetString(), seed);
            var text = row.GetProperty("text").GetString()!;
            Assert.Equal(row.GetProperty("rawHash").GetInt64(), TavernChoiceMacros.Hash(text));
            var messages = row.TryGetProperty("messages", out var history) ? history.EnumerateArray().Select(message =>
                new TavernHistoryMacroMessage(message.GetProperty("is_user").GetBoolean() ? "user" : "character", message.GetProperty("mes").GetString()!)).ToArray() : [];
            var source = Source(seed) with { Character = Source(seed).Character with { Description = row.TryGetProperty("description", out var description) ? description.GetString()! : "" },
                HistoryMacros = TavernHistoryMacros.Read(messages, CancellationToken.None) };
            var persona = new TavernPersona(Guid.NewGuid(), "旅人", "", "", "prompt", 0, "system");
            var macros = new TavernIdentityMacros(source, persona, CancellationToken.None);
            var actual = macros.Expand(text, transform: row.TryGetProperty("escape", out var escape) && escape.GetBoolean() ? TavernRegex.EscapeMacro : null);
            if (row.TryGetProperty("nondeterministic", out _))
                Assert.Contains(actual, rows.Where(candidate => candidate.TryGetProperty("nondeterministic", out _) && candidate.GetProperty("text").GetString() == text)
                    .Select(candidate => candidate.GetProperty("expected").GetString()));
            else Assert.True(row.GetProperty("expected").GetString() == actual, row.GetProperty("name").GetString() + ": " + JsonSerializer.Serialize(actual));
        }
    }

    [Theory]
    [InlineData("{{pick:a,b}}")]
    [InlineData("{{random:a,b}}")]
    public void ChoicePassesShareLimitsAndDoNotReevaluateEarlierPasses(string macro)
    {
        var macros = new TavernIdentityMacros(Source("42"), null, CancellationToken.None);
        Assert.Equal("TAVERN_MACRO_LIMIT", Assert.Throws<ArgumentException>(() => macros.Expand(string.Concat(Enumerable.Repeat(macro, 4097)))).Message);
        Assert.Equal("ba", new TavernIdentityMacros(Source("42"), null, CancellationToken.None).Expand("{{random:{{reverse:ab}}}}"));
        Assert.Equal("a", new TavernIdentityMacros(Source("42"), null, CancellationToken.None).Expand("{{random:{{pick:a}}}}"));
        Assert.Equal("TAVERN_MACRO_LIMIT", Assert.Throws<ArgumentException>(() => new TavernIdentityMacros(Source("42"), null, CancellationToken.None)
            .Expand("{{pick:a}}", maximumBytes: 16, transform: _ => new string('甲', 10))).Message);
    }

    [Fact]
    public void ChoiceParsingAndLargeSeedHashingAreBoundedAndCancellable()
    {
        var raw = string.Concat(Enumerable.Repeat("{{pick:x", 100000)) + "}malformed";
        Assert.Equal(raw, new TavernIdentityMacros(Source("42"), null, CancellationToken.None).Expand(raw));
        var largeList = "{{pick:" + string.Concat(Enumerable.Repeat("a,", 200000)) + "a}}";
        Assert.Equal("a", new TavernIdentityMacros(Source("42"), null, CancellationToken.None).Expand(largeList));
        using var cancelled = new CancellationTokenSource(); var checks = 0;
        Assert.Throws<OperationCanceledException>(() => new TavernIdentityMacros(Source("42"), null, cancelled.Token).Expand(largeList,
            check: () => { if (++checks == 4) cancelled.Cancel(); }));
        var expensive = new TavernIdentityMacros(Source(new string('x', 1024 * 1024)), null, CancellationToken.None);
        Assert.Equal("TAVERN_MACRO_LIMIT", Assert.Throws<ArgumentException>(() => expensive.Expand(string.Concat(Enumerable.Repeat("{{pick:a}}", 129)))).Message);
    }

    private static TavernContextSource Source(string seed)
    {
        var now = DateTimeOffset.UtcNow;
        var character = new TavernContextCharacter(Guid.NewGuid(), 1, "角色", "", "", "", "");
        return new(new(Guid.NewGuid(), character.Id, "角色", "chat", 1, now, now), character, [], 0, ChoiceSeed: seed);
    }
}
