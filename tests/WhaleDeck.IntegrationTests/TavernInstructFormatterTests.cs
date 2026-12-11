using System.Reflection;
using System.Text;
using System.Text.Json;
using WhaleDeck.Application.Services;

namespace WhaleDeck.IntegrationTests;

[Collection("Tavern regex settings resource budget")]
public sealed class TavernInstructFormatterTests
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    [Fact]
    public void FormattingAndStopsMatchAllActualPinnedFunctionsAndRetainAllOriginalInputs()
    {
        using var fixture = JsonDocument.Parse(Assembly.GetExecutingAssembly()
            .GetManifestResourceStream("WhaleDeck.IntegrationTests.Fixtures.TavernInstruct.upstream.json")!);
        Assert.Equal("7e8663cd9c184a550b37238218bdd32c6efc68e9", fixture.RootElement.GetProperty("commit").GetString());
        var rows = fixture.RootElement.GetProperty("cases");
        Assert.Equal(1502, rows.GetArrayLength());
        var index = 0;
        foreach (var row in rows.EnumerateArray())
        {
            var input = row.GetProperty("input").Deserialize<OracleInput>(Json)!;
            var before = JsonSerializer.Serialize(input, Json);
            var formatter = Formatter(input);
            var args = input.Args;
            object actual = input.Operation switch
            {
                "chat" => formatter.FormatChat(args.Name!, args.Message!, args.IsUser, args.IsNarrator, args.ForceAvatar, args.ForceSequence),
                "prompt" => formatter.FormatPrompt(args.Name!, args.IsImpersonate, args.PromptBias!, args.IsQuiet, args.IsQuietToLoud),
                "story" => formatter.FormatStory(args.Story!),
                "examples" => formatter.FormatExamples(args.Blocks!),
                "stops" => formatter.GetStoppingSequences(args.IsPreset, args.UseStopStrings),
                "system" => formatter.FormatSystem(args.Story),
                _ => throw new InvalidOperationException("Unknown fixed instruct operation")
            };
            Assert.True(JsonElement.DeepEquals(JsonSerializer.SerializeToElement(actual, Json), row.GetProperty("expected")),
                $"Instruct {index}/{input.Operation}: {JsonSerializer.Serialize(actual, Json)} != {row.GetProperty("expected").GetRawText()}");
            Assert.Equal(before, JsonSerializer.Serialize(input, Json)); index++;
        }
    }

    [Fact]
    public void InvalidSettingsUnicodeAndCountsCannotReachSubstitution()
    {
        var calls = 0;
        string Expand(string value) { calls++; return value; }
        var names = new TavernInstructNames("user", "character");
        Assert.Equal("TAVERN_INSTRUCT_INVALID", Assert.Throws<ArgumentException>(() =>
            new TavernInstructFormatter(new() { NamesBehavior = "unknown" }, new(), names, Expand)).Message);
        Assert.Equal("TAVERN_INSTRUCT_INVALID", Assert.Throws<ArgumentException>(() =>
            new TavernInstructFormatter(new() { InputSuffix = "\ud800" }, new(), names, Expand)).Message);
        Assert.Equal("TAVERN_INSTRUCT_INVALID", Assert.Throws<ArgumentException>(() =>
            new TavernInstructFormatter(new(), new(StoryStringPosition: 3), names, Expand)).Message);
        Assert.Equal("TAVERN_INSTRUCT_INVALID", Assert.Throws<ArgumentException>(() =>
            new TavernInstructFormatter(new(), new(), names with { GroupNames = new string[257] }, Expand)).Message);
        var formatter = new TavernInstructFormatter(new(), new(), names, Expand);
        Assert.Equal("TAVERN_INSTRUCT_INVALID", Assert.Throws<ArgumentException>(() => formatter.FormatChat("name", "text", false, forceSequence: 3)).Message);
        Assert.Equal("TAVERN_INSTRUCT_INVALID", Assert.Throws<ArgumentException>(() => formatter.FormatChat("name", "\udc00", false)).Message);
        Assert.Equal("TAVERN_INSTRUCT_INVALID", Assert.Throws<ArgumentException>(() => formatter.FormatExamples(new string[4097])).Message);
        Assert.Equal(0, calls);
    }

    [Fact]
    public void Utf8FieldOutputAndReplacementExpansionRemainBoundedBeforeLargeCombinations()
    {
        static string Identity(string value) => value;
        var names = new TavernInstructNames("user", "character");
        var exact = new string('x', TavernInstructFormatter.MaximumFieldBytes);
        Assert.Equal(TavernInstructFormatter.MaximumFieldBytes, Encoding.UTF8.GetByteCount(exact));
        var formatter = new TavernInstructFormatter(new() { Wrap = false, Macro = false, InputSequence = exact }, new(), names, Identity);
        Assert.Equal(exact + "body", formatter.FormatChat("name", "body", true));
        Assert.Equal("TAVERN_INSTRUCT_LIMIT", Assert.Throws<ArgumentException>(() =>
            new TavernInstructFormatter(new() { InputSequence = new string('中', TavernInstructFormatter.MaximumFieldBytes / 3 + 1) }, new(), names, Identity)).Message);
        var settings = new TavernInstructSettings { InputSequence = string.Concat(Enumerable.Repeat("{{name}}", 8192)), Macro = true, Wrap = false };
        Assert.Equal("TAVERN_INSTRUCT_LIMIT", Assert.Throws<ArgumentException>(() =>
            new TavernInstructFormatter(settings, new(), names, Identity).FormatChat(new string('x', 4096), "", true)).Message);
        var largest = new string('x', TavernInstructFormatter.MaximumOutputBytes);
        Assert.Equal(largest, new TavernInstructFormatter(new() { Macro = false, Wrap = false }, new(), names, Identity).FormatChat("", largest, false));
        Assert.Equal("TAVERN_INSTRUCT_LIMIT", Assert.Throws<ArgumentException>(() =>
            new TavernInstructFormatter(new() { Macro = false, Wrap = true }, new(), names, Identity).FormatChat("", largest, false)).Message);
    }

    [Fact]
    public void CancellationLateSuccessfulCallbacksAndInvalidCallbackResultsReturnNoOutput()
    {
        var names = new TavernInstructNames("user", "character");
        using var before = new CancellationTokenSource(); before.Cancel();
        Assert.Throws<OperationCanceledException>(() => new TavernInstructFormatter(new(), new(), names, text => text, before.Token));
        using var during = new CancellationTokenSource();
        var formatter = new TavernInstructFormatter(new(), new(), names, text => { during.Cancel(); return text; }, during.Token);
        Assert.Throws<OperationCanceledException>(() => formatter.FormatChat("name", "text", true));
        var late = new TavernInstructFormatter(new(), new(), names, text => { Thread.Sleep(2100); return text; });
        Assert.Equal("TAVERN_INSTRUCT_LIMIT", Assert.Throws<ArgumentException>(() => late.FormatChat("name", "text", true)).Message);
        var invalid = new TavernInstructFormatter(new(), new(), names, _ => "\ud800");
        Assert.Equal("TAVERN_INSTRUCT_INVALID", Assert.Throws<ArgumentException>(() => invalid.FormatChat("name", "text", true)).Message);
    }

    [Fact]
    public void GroupNamesAreCapturedAndIndependentConcurrentAttemptsShareNoFormattingState()
    {
        var groupNames = new[] { "other" };
        var formatter = new TavernInstructFormatter(new() { Macro = false, Wrap = false }, new(), new("user", "character", true, groupNames), text => text);
        groupNames[0] = "changed";
        Assert.Equal("other: text", Assert.Single(formatter.FormatExamples(["<START>\nother: text"])));
        Parallel.For(0, 4, index =>
        {
            var name = "role-" + index;
            var current = new TavernInstructFormatter(new() { NamesBehavior = "always", Wrap = false }, new(), new("user", name), text => text);
            Assert.Equal(name + ": reply", current.FormatChat(name, "reply", false));
        });
    }

    [Fact]
    public void SpecialReplacementExpansionChecksAllocationBeforeMaterializingRepeatedSuffixSlices()
    {
        var expanded = "{{name}}" + new string('x', 65528);
        var replacement = string.Concat(Enumerable.Repeat("$'", 2048));
        var formatter = new TavernInstructFormatter(new(), new(), new("user", "character"), _ => expanded);
        var before = GC.GetAllocatedBytesForCurrentThread();
        Assert.Equal("TAVERN_INSTRUCT_LIMIT", Assert.Throws<ArgumentException>(() => formatter.FormatChat(replacement, "", true)).Message);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.True(allocated < TavernInstructFormatter.MaximumWorkBytes,
            $"Replacement rejection allocated {allocated} bytes before enforcing its work/output budget.");
    }

    [Fact]
    public void ManyEmptyExampleLinesPreserveTheOriginalFallbackWithoutAllocatingALineArray()
    {
        var block = new string('\n', 4 * 1024 * 1024);
        var formatter = new TavernInstructFormatter(new() { Macro = false, Wrap = false }, new(), new("user", "character"), text => text);
        var before = GC.GetAllocatedBytesForCurrentThread();
        Assert.Equal(block, Assert.Single(formatter.FormatExamples([block])));
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.True(allocated < 8 * 1024 * 1024,
            $"Empty example lines allocated {allocated} bytes instead of being scanned as bounded spans.");
    }

    private static TavernInstructFormatter Formatter(OracleInput input) => new(input.Settings, input.Context, input.Names,
        text => text.Replace("{{user}}", input.Names.User, StringComparison.OrdinalIgnoreCase)
            .Replace("{{char}}", input.Names.Character, StringComparison.OrdinalIgnoreCase));
    private sealed record OracleInput(string Operation, TavernInstructSettings Settings, TavernInstructContext Context, TavernInstructNames Names, OracleArgs Args);
    private sealed record OracleArgs(string? Name = null, string? Message = null, bool IsUser = false, bool IsNarrator = false,
        bool ForceAvatar = false, int ForceSequence = 0, bool IsImpersonate = false, string? PromptBias = null,
        bool IsQuiet = false, bool IsQuietToLoud = false, string? Story = null, string[]? Blocks = null,
        bool IsPreset = false, bool? UseStopStrings = null);
}
