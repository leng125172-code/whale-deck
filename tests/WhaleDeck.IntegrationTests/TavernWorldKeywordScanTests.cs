using System.Reflection;
using System.Text.Json;
using WhaleDeck.Application.Services;
using WhaleDeck.Infrastructure;

namespace WhaleDeck.IntegrationTests;

[Collection("Tavern regex settings resource budget")]
public sealed class TavernWorldKeywordScanTests
{
    [Fact]
    public void KeywordsMatchTheActualPinnedUpstreamBufferAndRegexpFunctions()
    {
        using var input = Golden();
        using var runtime = new TavernWorldKeywordRuntimeFactory().Create(CancellationToken.None);
        foreach (var row in input.RootElement.GetProperty("cases").EnumerateArray())
        {
            var actual = TavernWorldKeywordScan.MatchKey(row.GetProperty("text").GetString()!, row.GetProperty("key").GetString()!,
                row.GetProperty("caseSensitive").GetBoolean(), row.GetProperty("wholeWords").GetBoolean(), runtime);
            Assert.True(actual == row.GetProperty("expected").GetBoolean(), row.GetRawText());
        }
    }

    [Fact]
    public void InitialDepthAndAdditionalSourcesMatchTheActualPinnedUpstreamBuffer()
    {
        using var input = Golden();
        foreach (var row in input.RootElement.GetProperty("buffers").EnumerateArray())
        {
            using var runtime = new TavernWorldKeywordRuntimeFactory().Create(CancellationToken.None);
            var key = row.GetProperty("key").GetString()!;
            var source = Source([new(0, [key], [], "entry", "not-in-keyword-output", Source: row.GetProperty("options").Clone())],
                row.GetProperty("messages").EnumerateArray().Select(item => item.GetString()!).Reverse().ToArray(),
                new(row.GetProperty("depth").GetInt32(), false));
            var result = TavernWorldKeywordScan.Evaluate(source, null, runtime, CancellationToken.None);
            Assert.True((result.Matched == 1) == row.GetProperty("expected").GetBoolean(), row.GetRawText());
        }
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(1, true)]
    [InlineData(2, false)]
    [InlineData(3, false)]
    public void SecondaryLogicHasDistinctAnyAllAndNegativeRules(int logic, bool matches)
    {
        using var runtime = new TavernWorldKeywordRuntimeFactory().Create(CancellationToken.None);
        var source = Source([new(0, ["primary"], ["secondary", "absent"], "entry", "body", SelectiveLogic: logic)], ["primary secondary"]);
        Assert.Equal(matches ? 1 : 0, TavernWorldKeywordScan.Evaluate(source, null, runtime, CancellationToken.None).Matched);
    }

    [Fact]
    public void ConstantDisabledMacroAndInvalidFieldsRemainDistinctFromFinalActivation()
    {
        using var runtime = new TavernWorldKeywordRuntimeFactory().Create(CancellationToken.None);
        var source = Source([
            new(0, [], [], "constant", "body", Constant: true),
            new(1, [], [], "disabled", "body", Enabled: false, Constant: true),
            new(2, ["{{getvar::missing}}"], [], "macros", "body"),
            new(3, ["primary"], [], "invalid", "body", Source: JsonSerializer.SerializeToElement(new { scanDepth = "bad" })),
            new(4, [], [], "no keys", "body"),
            new(5, ["{{random:primary}}"], [], "choice", "body")], ["primary"]);
        var result = TavernWorldKeywordScan.Evaluate(source, null, runtime, CancellationToken.None);
        Assert.Equal(["constant", "disabled", "requires-macros", "invalid-options", "no-keys", "matched"], result.Items.Select(item => item.Status));
        Assert.Equal(2, result.Matched); Assert.Equal(2, result.Unresolved);
        Assert.False(result.ActivationEvaluated); Assert.False(result.PromptApplied);
    }

    [Fact]
    public void RegexBacktrackingIsBoundedAndRegexDataCannotExecuteJavascript()
    {
        using var runtime = new TavernWorldKeywordRuntimeFactory().Create(CancellationToken.None);
        Assert.Null(runtime.Regex("'); throw new Error('injected'); //", "", "no source evaluation"));
        var source = Source([new(0, ["/(a+)+$/"], [], "bounded", "body")], [new string('a', 20000) + "!"]);
        var result = TavernWorldKeywordScan.Evaluate(source, null, runtime, CancellationToken.None);
        Assert.Equal("regex-timeout", Assert.Single(result.Items).Status);
        Assert.Equal(1, result.Unresolved);
    }

    [Fact]
    public void EntryAndWorkLimitsRejectInsteadOfSilentlyTruncating()
    {
        using var runtime = new TavernWorldKeywordRuntimeFactory().Create(CancellationToken.None);
        var tooMany = Source(Enumerable.Range(0, 8193).Select(id => new TavernWorldEntry(id, [], [], "constant", "", Constant: true)).ToArray(), []);
        Assert.Equal("TAVERN_WORLD_SCAN_LIMIT", Assert.Throws<ArgumentException>(() => TavernWorldKeywordScan.Evaluate(tooMany, null, runtime, CancellationToken.None)).Message);
        var expensive = Source([new(0, Enumerable.Range(0, 200).Select(id => "never-" + id).ToArray(), [], "bounded", "")], [new string('x', 1024 * 1024)]);
        Assert.Equal("TAVERN_WORLD_SCAN_LIMIT", Assert.Throws<ArgumentException>(() => TavernWorldKeywordScan.Evaluate(expensive, null, runtime, CancellationToken.None)).Message);
    }

    private static JsonDocument Golden() => JsonDocument.Parse(Assembly.GetExecutingAssembly()
        .GetManifestResourceStream("WhaleDeck.IntegrationTests.Fixtures.TavernWorldScan.upstream.json")!);

    private static TavernContextSource Source(TavernWorldEntry[] entries, string[] messages, TavernWorldScanDraft? settings = null)
    {
        var role = Guid.NewGuid(); var chat = Guid.NewGuid(); var persona = Guid.NewGuid(); var book = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        return new(new(chat, role, "role", "chat", 1, now, now),
            new(role, 1, "role", "description", "personality", "scenario", "", CreatorNotes: "creator-notes", DepthPrompt: "depth-prompt"),
            messages.Select((text, index) => new TavernContextMessage(Guid.NewGuid(), index, "user", text)).ToArray(), 0,
            Personas: new(1, new([new(persona, "identity", "", "persona", "prompt", 4, "system")], persona, null)),
            WorldBooks: new([new("global", Guid.Empty, 1, [book])], [new(book, 1, new("book", "", entries), now)], new(1, settings ?? new(2, false))));
    }
}
