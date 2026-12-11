using System.Reflection;
using System.Text.Json;
using WhaleDeck.Application.Services;
using WhaleDeck.Infrastructure;

namespace WhaleDeck.IntegrationTests;

[Collection("Tavern regex settings resource budget")]
public sealed class TavernWorldFilterTests
{
    private static readonly string[] ImportedNames = ["file"];
    private static readonly string[] QuietTriggers = ["quiet"];
    [Fact]
    public void ResolvedPredicatesMatchTheUnchangedPinnedUpstreamBlock()
    {
        using var document = JsonDocument.Parse(Assembly.GetExecutingAssembly()
            .GetManifestResourceStream("WhaleDeck.IntegrationTests.Fixtures.TavernWorldFilters.upstream.json")!);
        var root = document.RootElement;
        var characters = root.GetProperty("characterIds").Deserialize<Guid[]>()!;
        var tags = root.GetProperty("tagIds").Deserialize<Guid[]>()!;
        var count = 0;
        foreach (var row in root.GetProperty("cases").EnumerateArray())
        {
            var entry = row.GetProperty("entry"); var raw = entry.GetProperty("characterFilter");
            var ids = raw.GetProperty("names").Deserialize<Guid[]>()!;
            var tagIds = raw.GetProperty("tags").Deserialize<Guid[]>()!;
            var source = TavernWorldFilters.Write(entry, new(0, raw.GetProperty("isExclude").GetBoolean(), ids, [], true), tagIds);
            var filter = TavernWorldFilters.Compile(row.GetProperty("characterId").GetGuid(),
                new(characters, tags, row.GetProperty("currentTags").Deserialize<Guid[]>()!), row.GetProperty("mode").GetString()!);
            Assert.Equal(row.GetProperty("expected").GetString(), filter(source)); count++;
        }
        Assert.Equal(648, count);
    }

    [Theory]
    [InlineData("{\"triggers\":\"normal\"}", "invalid-filter")]
    [InlineData("{\"characterFilter\":{\"names\":[\"avatar-file\"]}}", "requires-filter-mapping")]
    [InlineData("{\"character_filter\":{\"tags\":[\"upstream-local-id\"]}}", "requires-filter-mapping")]
    [InlineData("{\"characterFilter\":false}", "requires-filter-mapping")]
    [InlineData("{\"whaledeckCharacterFilter\":{\"version\":99}}", "invalid-filter")]
    [InlineData("{\"characterFilter\":{\"names\":[],\"tags\":[]}}", null)]
    public void InvalidAndUnmappedImportsNeverBecomeImplicitlyEligible(string json, string? status)
    {
        using var input = JsonDocument.Parse(json);
        Assert.Equal(status, TavernWorldFilters.Compile(Guid.NewGuid(), TavernWorldFilterContext.Empty, "normal")(input.RootElement));
    }

    [Fact]
    public void DisabledAndGenerationFiltersPrecedeConstantsAndKeywordEvaluation()
    {
        using var runtime = new TavernWorldKeywordRuntimeFactory().Create(CancellationToken.None);
        var role = Guid.NewGuid(); var now = DateTimeOffset.UtcNow;
        var imported = JsonSerializer.SerializeToElement(new { characterFilter = new { names = ImportedNames } });
        var restricted = JsonSerializer.SerializeToElement(new { triggers = QuietTriggers });
        var book = new TavernWorldBook(Guid.NewGuid(), 1, new("filters", "", [
            new(0, [], [], "disabled", "", Enabled: false, Constant: true, Source: imported),
            new(1, [], [], "mode", "", Constant: true, Source: restricted),
            new(2, [], [], "unmapped", "", Constant: true, Source: imported)]), now);
        var source = new TavernContextSource(new(Guid.NewGuid(), role, "role", "chat", 1, now, now), new(role, 1, "role", "", "", "", ""), [], 0,
            WorldBooks: new([new("global", Guid.Empty, 1, [book.Id])], [book]));
        var result = TavernWorldKeywordScan.Evaluate(source, null, runtime, CancellationToken.None);
        Assert.Equal(["disabled", "generation-filtered", "requires-filter-mapping"], result.Items.Select(item => item.Status));
        Assert.Equal(0, result.Matched); Assert.Equal(1, result.Unresolved);
        Assert.False(result.ActivationEvaluated); Assert.False(result.PromptApplied);
        Assert.Equal("normal", result.GenerationMode);
    }

    [Fact]
    public void UnknownReferencesAndKnownDeletedTagsHaveDifferentDecisions()
    {
        var role = Guid.NewGuid(); var tag = Guid.NewGuid();
        var source = TavernWorldFilters.Write(null, new(0, false, [], []), [tag]);
        Assert.Equal("requires-filter-mapping", TavernWorldFilters.Compile(role, TavernWorldFilterContext.Empty, "normal")(source));
        Assert.Equal("tag-filtered", TavernWorldFilters.Compile(role, new([], [tag], []), "normal")(source));
        var excluded = TavernWorldFilters.Write(null, new(0, true, [], []), [tag]);
        Assert.Null(TavernWorldFilters.Compile(role, new([], [tag], []), "normal")(excluded));
    }

    [Fact]
    public void ExplicitMappingPreservesRawImportsAndUnknownNativeFields()
    {
        using var input = JsonDocument.Parse("{\"future\":{\"keep\":true},\"characterFilter\":{\"tags\":[\"old-id\"]},\"whaledeckCharacterFilter\":{\"unknown\":42}}");
        var source = TavernWorldFilters.Write(input.RootElement, new(0, false, [], [], true), []);
        Assert.Equal(42, source.GetProperty(TavernWorldFilters.Field).GetProperty("unknown").GetInt32());
        Assert.Equal("old-id", source.GetProperty("characterFilter").GetProperty("tags")[0].GetString());
        Assert.True(source.GetProperty("future").GetProperty("keep").GetBoolean());
        Assert.Null(TavernWorldFilters.Compile(Guid.NewGuid(), TavernWorldFilterContext.Empty, "normal")(source));
    }

    [Fact]
    public void CharacterCardExtensionsRoundTripRawAndMappedFiltersWithoutGuessingNames()
    {
        const string input = """
            {"entries":[{"id":7,"keys":[],"content":"body","enabled":true,"insertion_order":100,
              "extensions":{"character_filter":{"names":["avatar-file"],"tags":["local-upstream-id"]},
                "whaledeck_character_filter":{"version":1,"isExclude":false,"characterIds":[],"tagIds":[],"mappedUpstream":true,"future":42},
                "triggers":["quiet","future-mode"]}}]}
            """;
        using var json = JsonDocument.Parse(input);
        var read = TavernCharacterBook.Read(json.RootElement, "filters");
        var entry = Assert.Single(read.Entries!);
        Assert.True(TavernWorldFilters.TryRead(entry.Source, out var filter)); Assert.True(filter!.MappedUpstream);
        Assert.Equal("avatar-file", entry.Source!.Value.GetProperty("characterFilter").GetProperty("names")[0].GetString());
        var saved = TavernWorldBookJson.Read(TavernWorldBookJson.Write(read), null);
        var output = TavernCharacterBook.Write(saved)["entries"]![0]!["extensions"]!;
        Assert.Equal("local-upstream-id", output["character_filter"]!["tags"]![0]!.GetValue<string>());
        Assert.Equal(42, output["whaledeck_character_filter"]!["future"]!.GetValue<int>());
        Assert.Equal("future-mode", output["triggers"]![1]!.GetValue<string>());
    }

    [Fact]
    public void BindingCommandsBoundUniqueReferencesAndNeverNormalizeToAnotherTagIdentity()
    {
        var draft = new TavernWorldBookDraft("filters", "", [new(1, [], [], "", "")]);
        var tags = Enumerable.Range(0, 64).Select(number => "tag-" + number).ToArray();
        Assert.Equal(64, Assert.Single(TavernWorldFilters.NormalizeBindings(draft, [new(1, false, [], tags)])!).TagNames.Length);
        foreach (var binding in new[] { new TavernWorldFilterBinding(2, false, [], []), new(1, false, [], ["same", "SAME"]),
            new(1, false, [], tags, TagIds: [Guid.NewGuid()]), new(1, false, [Guid.Empty], []) })
            Assert.Throws<ArgumentException>(() => TavernWorldFilters.NormalizeBindings(draft, [binding]));
    }
}
