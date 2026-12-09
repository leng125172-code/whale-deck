using System.Reflection;
using System.Text.Json;
using WhaleDeck.Application.Services;
using WhaleDeck.Infrastructure.Persistence;

namespace WhaleDeck.IntegrationTests;

public sealed class TavernWorldPlacementTests
{
    [Fact]
    public void RoutedPositionsAndAuthorNoteTextMatchTheUnmodifiedFixedBuilder()
    {
        using var fixture = Fixture();
        foreach (var row in fixture.RootElement.GetProperty("layoutCases").EnumerateArray())
        {
            var calls = new List<(string Content, int? Depth, string Placement, bool Markdown, bool Prompt)>();
            var plan = Build(row, calls); var expected = row.GetProperty("expected");
            Assert.Equal(expected.GetProperty("before").GetString(), plan.Before);
            Assert.Equal(expected.GetProperty("after").GetString(), plan.After);
            Assert.Equal(expected.GetProperty("examples").EnumerateArray().Select(item =>
                (item.GetProperty("position").GetInt32() == 0, item.GetProperty("content").GetString()!)), plan.Examples.Select(item => (item.Before, item.Content)));
            Assert.Equal(Strings(expected.GetProperty("noteBefore")), plan.AuthorNoteBefore);
            Assert.Equal(Strings(expected.GetProperty("noteAfter")), plan.AuthorNoteAfter);
            var depths = expected.GetProperty("depths").EnumerateArray().ToArray(); Assert.Equal(depths.Length, plan.DepthEntries.Length);
            for (var index = 0; index < depths.Length; index++)
            {
                Assert.Equal(depths[index].GetProperty("depth").GetInt32(), plan.DepthEntries[index].Depth);
                Assert.Equal(depths[index].GetProperty("role").GetInt32(), plan.DepthEntries[index].Role);
                Assert.Equal(Strings(depths[index].GetProperty("entries")), plan.DepthEntries[index].Entries);
            }
            var outlets = expected.GetProperty("outlets").EnumerateObject().ToArray(); Assert.Equal(outlets.Length, plan.Outlets.Count);
            foreach (var outlet in outlets) Assert.Equal(Strings(outlet.Value), plan.Outlets[outlet.Name]);
            var note = row.TryGetProperty("note", out var n) ? n.GetString()! : "old";
            var enabled = !row.TryGetProperty("noteEnabled", out var e) || e.GetBoolean();
            Assert.Equal(expected.GetProperty("note").GetString(), TavernWorldPlacement.ApplyAuthorNote(note, enabled, plan, CancellationToken.None));
            Assert.Equal(expected.GetProperty("calls").EnumerateArray().Select(item =>
                (item.GetProperty("content").GetString()!, item.GetProperty("depth").ValueKind == JsonValueKind.Null ? (int?)null : item.GetProperty("depth").GetInt32(),
                    item.GetProperty("placement").GetString()!, item.GetProperty("isMarkdown").GetBoolean(), item.GetProperty("isPrompt").GetBoolean())), calls);
        }
    }

    [Fact]
    public void DepthRolesContinuePlacementAndSubstitutionMatchTheFixedChatInjection()
    {
        using var fixture = Fixture();
        foreach (var row in fixture.RootElement.GetProperty("historyCases").EnumerateArray())
        {
            var original = row.GetProperty("messages").EnumerateArray().Select((item, index) =>
                new TavernContextItem("history", item.GetProperty("role").GetString()!, item.GetProperty("content").GetString()!,
                    item.GetProperty("content").GetString()!.Length, MessageId(index), item.GetProperty("name").GetString())).ToArray();
            var plan = Empty with
            {
                DepthEntries = row.GetProperty("depths").EnumerateArray().Select(item => new TavernWorldDepthPlacement(
                item.GetProperty("depth").GetInt32(), item.GetProperty("role").GetInt32(), Strings(item.GetProperty("entries")))).ToArray()
            };
            var decorate = row.GetProperty("decorate").GetBoolean();
            var result = TavernWorldPlacement.InjectHistory(original, plan, row.GetProperty("continue").GetBoolean(), "人类", "角色",
                text => decorate ? " \n" + text + "  " : text, new LengthTokenizer(), TavernTokenizer.Cl100kBase, CancellationToken.None);
            var expected = row.GetProperty("expected").EnumerateArray().ToArray();
            Assert.True(expected.Length == result.Length, row.GetRawText());
            for (var index = 0; index < result.Length; index++)
            {
                var want = expected[index]; var actual = result[index];
                Assert.True(want.GetProperty("content").GetString() == actual.Content && want.GetProperty("role").GetString() == actual.Role &&
                    want.GetProperty("name").GetString() == actual.Name, row.GetRawText());
                Assert.Equal(actual.Content.Length, actual.TextTokens);
                if (want.GetProperty("original").ValueKind == JsonValueKind.Null) { Assert.Null(actual.MessageId); Assert.Equal("world.depth", actual.Kind); }
                else Assert.Same(original[want.GetProperty("original").GetInt32()], actual);
            }
        }
    }

    [Fact]
    public void ExampleBlockHeadersOrderAndCarriageReturnsMatchTheFixedFunctions()
    {
        using var fixture = Fixture();
        foreach (var row in fixture.RootElement.GetProperty("exampleCases").EnumerateArray())
        {
            string Substitute(string text) => row.GetProperty("substitutions").TryGetProperty(text, out var value) ? value.GetString()! : text;
            string Replace(string text) => Substitute(text).Replace("\r", "", StringComparison.Ordinal);
            var chat = row.GetProperty("chatCompletion").GetBoolean(); var instruct = row.GetProperty("instruct").GetBoolean();
            var separator = row.GetProperty("separator").GetString()!;
            var initial = TavernWorldExamples.Parse(Replace(row.GetProperty("base").GetString()!), chat, instruct, separator, Substitute, CancellationToken.None);
            var plan = Empty with
            {
                Examples = row.GetProperty("insertions").EnumerateArray().Select(item =>
                new TavernWorldExamplePlacement(item.GetProperty("before").GetBoolean(), item.GetProperty("content").GetString()!)).ToArray()
            };
            Assert.True(Strings(row.GetProperty("expected")).SequenceEqual(TavernWorldExamples.Apply(initial, plan,
                chat, instruct, separator, Replace, Substitute, CancellationToken.None)), row.GetRawText());
        }
    }

    [Fact]
    public void NamedOutletMacroCaseWhitespaceLineBoundariesAndSinglePassMatchTheFixedRegistration()
    {
        using var fixture = Fixture();
        foreach (var row in fixture.RootElement.GetProperty("outletCases").EnumerateArray())
        {
            var plan = Empty with { Outlets = row.GetProperty("outlets").EnumerateObject().ToDictionary(item => item.Name, item => Strings(item.Value), StringComparer.Ordinal) };
            Assert.Equal(row.GetProperty("expected").GetString(), TavernWorldPlacement.ExpandOutlets(row.GetProperty("text").GetString()!, plan, CancellationToken.None));
        }
    }

    [Fact]
    public void PrototypeNamedOutletIsRetainedAsOrdinaryPrivateData()
    {
        using var fixture = Fixture();
        foreach (var row in fixture.RootElement.GetProperty("reviewedDifferences").EnumerateArray())
        {
            var plan = Build(row, []); var name = row.GetProperty("safeOutletName").GetString()!;
            Assert.False(row.GetProperty("expected").GetProperty("outlets").TryGetProperty(name, out _));
            Assert.Equal(Strings(row.GetProperty("safeContents")), plan.Outlets[name]);
            Assert.Equal("high\nlow", TavernWorldPlacement.ExpandOutlets("{{outlet::__proto__}}", plan, CancellationToken.None));
        }
    }

    [Theory]
    [InlineData(TavernTokenizer.Cl100kBase)]
    [InlineData(TavernTokenizer.O200kBase)]
    public void InjectedMessagesUseTheActualTokenizerAndPreserveRawSavedHistory(TavernTokenizer encoding)
    {
        var original = new TavernContextItem("history", "user", "{{outlet::slot}}", 9, Guid.NewGuid(), "saved");
        var plan = Empty with { DepthEntries = [new(0, 0, ["你好 {{outlet::slot}} "])], Outlets = new Dictionary<string, string[]> { ["slot"] = ["旅人"] } };
        var tokenizer = new TavernTextTokenizer();
        var result = TavernWorldPlacement.InjectHistory([original], plan, false, "用户", "角色",
            text => TavernWorldPlacement.ExpandOutlets(text, plan, CancellationToken.None), tokenizer, encoding, CancellationToken.None);
        Assert.Same(original, result[0]); Assert.Equal("你好 旅人", result[1].Content);
        Assert.Equal(tokenizer.Count(result[1].Content, encoding), result[1].TextTokens); Assert.Equal("system", result[1].Role);
        Assert.Equal("{{outlet::slot}}", original.Content);
    }

    [Theory]
    [InlineData(8, 0, 0)]
    [InlineData(0, 1001, 0)]
    [InlineData(0, 0, 3)]
    public void InvalidDestinationMetadataRejectsBeforeTransform(int position, int depth, int role)
    {
        var item = Selected(0, "raw", position, depth, role);
        Assert.Equal("TAVERN_WORLD_PLACEMENT_INVALID", Assert.Throws<ArgumentException>(() =>
            TavernWorldPlacement.Build(Activation([item]), (_, _) => throw new InvalidOperationException("No transform"), CancellationToken.None)).Message);
    }

    [Fact]
    public void DuplicateSelectedIdentityRejectsAndCallbackCancellationDoesNotChangeSources()
    {
        var item = Selected(0, "raw");
        Assert.Equal("TAVERN_WORLD_PLACEMENT_INVALID", Assert.Throws<ArgumentException>(() =>
            TavernWorldPlacement.Build(Activation([item, item]), (_, _) => "", CancellationToken.None)).Message);
        using var stop = new CancellationTokenSource();
        Assert.Throws<OperationCanceledException>(() => TavernWorldPlacement.Build(Activation([item]), (entry, _) =>
        { stop.Cancel(); return entry.Content; }, stop.Token));
        Assert.Equal("raw", item.Content); Assert.Equal("raw", item.Source.Entry.Content);
    }

    [Fact]
    public void OversizedInputsAreRejectedBeforeCallbacksAndOversizedOutputsNeverPublish()
    {
        var large = new string('x', TavernContext.MaximumBytes + 1);
        Assert.Equal("TAVERN_WORLD_PLACEMENT_LIMIT", Assert.Throws<ArgumentException>(() =>
            TavernWorldPlacement.Build(Activation([Selected(0, large)]), (_, _) => throw new InvalidOperationException("No transform"), CancellationToken.None)).Message);
        Assert.Equal("TAVERN_WORLD_PLACEMENT_LIMIT", Assert.Throws<ArgumentException>(() =>
            TavernWorldPlacement.Build(Activation([Selected(0, "small")]), (_, _) => large, CancellationToken.None)).Message);
        var plan = Empty with { Examples = [new(true, large)] };
        Assert.Equal("TAVERN_WORLD_PLACEMENT_LIMIT", Assert.Throws<ArgumentException>(() => TavernWorldExamples.Apply([], plan, true, false, "",
            _ => throw new InvalidOperationException("No transform"), text => text, CancellationToken.None)).Message);
    }

    [Fact]
    public void OutletExpansionAndMalformedPrefixWorkAreBounded()
    {
        var plan = Empty with { Outlets = new Dictionary<string, string[]> { ["slot"] = [new string('x', 1024 * 1024)] } };
        Assert.Equal("TAVERN_WORLD_PLACEMENT_LIMIT", Assert.Throws<ArgumentException>(() => TavernWorldPlacement.ExpandOutlets(
            string.Join(' ', Enumerable.Repeat("{{outlet::slot}}", 17)), plan, CancellationToken.None)).Message);
        Assert.Equal("TAVERN_WORLD_PLACEMENT_LIMIT", Assert.Throws<ArgumentException>(() => TavernWorldPlacement.ExpandOutlets(
            string.Concat(Enumerable.Repeat("{{outlet::", 10000)), Empty, CancellationToken.None)).Message);
    }

    [Fact]
    public void HistoryCannotExceedCombinedBytesAndExampleBlocksCannotGrowWithoutBound()
    {
        var plan = Empty with { DepthEntries = [new(0, 0, [new string('x', TavernContext.MaximumBytes)])] };
        Assert.Equal("TAVERN_WORLD_PLACEMENT_LIMIT", Assert.Throws<ArgumentException>(() => TavernWorldPlacement.InjectHistory(
            [new("history", "user", "y", 1)], plan, false, "user", "role", text => text, new ForbiddenTokenizer(), TavernTokenizer.Cl100kBase, CancellationToken.None)).Message);
        Assert.Equal("TAVERN_WORLD_PLACEMENT_LIMIT", Assert.Throws<ArgumentException>(() => TavernWorldExamples.Parse(
            string.Concat(Enumerable.Repeat("<START>", 8193)), true, false, "", text => text, CancellationToken.None)).Message);
    }

    [Fact]
    public void EmptyTransformedContentAndUnnamedOutletsHaveExplicitDecisions()
    {
        var a = Selected(0, "drop"); var b = Selected(1, "missing", 7);
        var plan = TavernWorldPlacement.Build(Activation([a, b]), (item, _) => item == a ? "" : item.Content, CancellationToken.None);
        Assert.Equal(["empty-content", "missing-outlet"], plan.Decisions.Select(item => item.Status));
        Assert.Empty(plan.Before); Assert.Empty(plan.Outlets);
    }

    private static TavernWorldPlacementPlan Build(JsonElement row, List<(string, int?, string, bool, bool)> calls)
    {
        var selected = row.GetProperty("entries").EnumerateArray().Select((item, uid) => Selected(uid, item.GetProperty("content").GetString()!,
            item.TryGetProperty("position", out var p) ? p.GetInt32() : 0, item.TryGetProperty("depth", out var d) ? d.GetInt32() : 4,
            item.TryGetProperty("role", out var r) ? r.GetInt32() : 0, item.TryGetProperty("order", out var o) ? o.GetInt32() : 100, item.Clone())).ToArray();
        return TavernWorldPlacement.Build(Activation(selected), (item, context) =>
        {
            calls.Add((item.Content, context.Depth, context.Placement, context.IsMarkdown, context.IsPrompt));
            return row.TryGetProperty("transforms", out var transforms) && transforms.TryGetProperty(item.Content, out var changed) ? changed.GetString()! : item.Content;
        }, CancellationToken.None);
    }
    private static JsonDocument Fixture() => JsonDocument.Parse(Assembly.GetExecutingAssembly()
        .GetManifestResourceStream("WhaleDeck.IntegrationTests.Fixtures.TavernWorldPlacement.upstream.json")!);
    private static string[] Strings(JsonElement array) => array.EnumerateArray().Select(item => item.GetString()!).ToArray();
    private static Guid MessageId(int index) => new(index + 1, 0, 0, new byte[8]);
    private static TavernWorldSelectedEntry Selected(int uid, string text, int position = 0, int depth = 4, int role = 0, int order = 100, JsonElement? source = null)
    {
        var entry = new TavernWorldEntry(uid, [], [], "entry", text, Constant: true, Position: position, Depth: depth, Role: role, Order: order, Source: source);
        var book = new TavernWorldBook(Guid.Parse("11111111-1111-4111-8111-111111111111"), 1, new("book", "", [entry]), DateTimeOffset.UnixEpoch);
        return new(new(book, entry, "global"), text);
    }
    private static TavernWorldActivationResult Activation(TavernWorldSelectedEntry[] selected) => new(selected, [], 1000, false, true, "complete", 0);
    private static TavernWorldPlacementPlan Empty => new("", "", [], [], [], [], new Dictionary<string, string[]>(StringComparer.Ordinal), []);
    private sealed class LengthTokenizer : ITavernTextTokenizer { public int Count(string text, TavernTokenizer encoding) => text.Length; }
    private sealed class ForbiddenTokenizer : ITavernTextTokenizer { public int Count(string text, TavernTokenizer encoding) => throw new InvalidOperationException("No tokenization"); }
}
