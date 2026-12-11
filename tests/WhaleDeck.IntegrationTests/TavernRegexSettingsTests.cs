using System.Text;
using System.Text.Json;
using WhaleDeck.Application.Services;

namespace WhaleDeck.IntegrationTests;

[CollectionDefinition("Tavern regex settings resource budget", DisableParallelization = true)]
public sealed class TavernRegexSettingsResourceTestGroup;

// The historical group name now covers real bounded regex and time runtimes.
// Run native deadlines and allocation checks without unrelated collection CPU
// pressure; preserve inputs, in-test concurrency, budgets and all assertions.
[Collection("Tavern regex settings resource budget")]
public sealed class TavernRegexSettingsTests
{
    [Fact]
    public void StandardSingleArrayAndVersionedFormatsPreserveUnknownFieldsAndProjectCurrentEdits()
    {
        const string raw = """{"id":"r","scriptName":"rule","findRegex":"/(a)/g","replaceString":"$1","trimStrings":["x\ny"],"placement":[5],"substituteRegex":2,"minDepth":null,"vendor":{"text":"<img src=x onerror=alert(1)>"},"enabled":true,"characterAllowed":true}""";
        foreach (var text in new[] { raw, "[" + raw + "]", "{\"schemaVersion\":1,\"scripts\":[" + raw + "]}" })
        {
            var script = Assert.Single(TavernRegexJson.Read(Encoding.UTF8.GetBytes(text)));
            Assert.Equal("x\ny", Assert.Single(script.TrimStrings)); Assert.Equal(2, script.SubstituteRegex);
            var edited = script with { ReplaceString = "CURRENT", Disabled = true, MinDepth = 3 };
            var bytes = TavernRegexJson.Write([edited]);
            using var output = JsonDocument.Parse(bytes); var row = output.RootElement.GetProperty("scripts")[0];
            Assert.Equal("CURRENT", row.GetProperty("replaceString").GetString()); Assert.True(row.GetProperty("disabled").GetBoolean());
            Assert.Equal(3, row.GetProperty("minDepth").GetInt32());
            Assert.Equal("<img src=x onerror=alert(1)>", row.GetProperty("vendor").GetProperty("text").GetString());
            Assert.True(row.GetProperty("characterAllowed").GetBoolean()); // Opaque data, never an execution grant.
            Assert.Equal("CURRENT", Assert.Single(TavernRegexJson.Read(bytes)).ReplaceString);
            Assert.Equal("$1", script.Source!.Value.GetProperty("replaceString").GetString());
        }
    }

    [Fact]
    public void LegacyMissingIdsGetAStableExportedIdAndMissingOptionalDefaultsAreExplicit()
    {
        var script = Assert.Single(TavernRegexJson.Read("""{"scriptName":"old","findRegex":"x","replaceString":"y","placement":[1]}"""u8.ToArray()));
        Assert.True(Guid.TryParse(script.Id, out _)); Assert.Empty(script.TrimStrings); Assert.False(script.Disabled);
        Assert.False(script.PromptOnly); Assert.Null(script.MinDepth); Assert.Equal(0, script.SubstituteRegex);
        Assert.Equal(script.Id, Assert.Single(TavernRegexJson.Read(TavernRegexJson.Write([script]))).Id);
    }

    [Theory]
    [InlineData("{\"schemaVersion\":2,\"scripts\":[]}")]
    [InlineData("{\"schemaVersion\":1,\"scripts\":[],\"scripts\":[]}")]
    [InlineData("{\"scriptName\":\"x\",\"placement\":[5],\"vendor\":{\"x\":1,\"x\":2}}")]
    [InlineData("{\"scriptName\":\"x\",\"placement\":[7]}")]
    [InlineData("{\"scriptName\":\"x\",\"placement\":[5],\"disabled\":\"true\"}")]
    [InlineData("{\"scriptName\":\"x\",\"placement\":[5],\"minDepth\":1.5}")]
    [InlineData("{\"scriptName\":\"x\",\"placement\":[5],\"substituteRegex\":3}")]
    [InlineData("{\"scriptName\":\"x\",\"placement\":[5],\"unknown\":\"\\u0000\"}")]
    [InlineData("{\"scriptName\":\"x\",\"placement\":[5],\"\\u0000\":true}")]
    public void InvalidAndDuplicatePropertiesRejectTheEntireImport(string text) =>
        Assert.Equal("TAVERN_REGEX_INVALID", Assert.Throws<ArgumentException>(() => TavernRegexJson.Read(Encoding.UTF8.GetBytes(text))).Message);

    [Fact]
    public void DuplicateIdsAndScopeCountsRejectWithoutMutatingSuppliedRules()
    {
        var rule = Script(); var source = new[] { rule, rule };
        Assert.Equal("TAVERN_REGEX_INVALID", Assert.Throws<ArgumentException>(() => TavernRegexSettingsService.Validate(new(0, true, source))).Message);
        Assert.Equal("r", source[0].Id);
        var scripts = Enumerable.Range(0, 65).Select(index => rule with { Id = index.ToString(System.Globalization.CultureInfo.InvariantCulture) }).ToArray();
        Assert.Equal("TAVERN_REGEX_INVALID", Assert.Throws<ArgumentException>(() => TavernRegexSettingsService.Validate(new(0, true, scripts))).Message);
    }

    [Fact]
    public void StoredOriginalAndExpandedExportMustBothFitAndNestedOriginalDuplicatesReject()
    {
        var huge = Script() with { ReplaceString = new string('x', TavernRegex.MaximumTextBytes) };
        Assert.Equal("TAVERN_REGEX_LIMIT", Assert.Throws<ArgumentException>(() => TavernRegexSettingsService.Validate(new(0, true, [huge]))).Message);
        using var duplicate = JsonDocument.Parse("""{"unknown":{"a":1,"a":2}}""");
        Assert.Equal("TAVERN_REGEX_INVALID", Assert.Throws<ArgumentException>(() => TavernRegexJson.Write([Script() with { Source = duplicate.RootElement.Clone() }])).Message);
        using var nonobject = JsonDocument.Parse("[]");
        Assert.Equal("TAVERN_REGEX_INVALID", Assert.Throws<ArgumentException>(() => TavernRegexJson.Write([Script() with { Source = nonobject.RootElement.Clone() }])).Message);
    }

    [Fact]
    public void ScopeConsentDefaultsAndExtensionDisableFollowServerOwnedSettings()
    {
        var id = Guid.NewGuid(); var global = TavernRegexSettingsService.Empty(Guid.Empty); var role = TavernRegexSettingsService.Empty(id);
        Assert.True(global.Enabled); Assert.False(role.Enabled); Assert.Equal(0, role.Version);
        var snapshot = new TavernRegexSnapshot(global with { Scripts = [Script()] }, role with { Scripts = [Script()] });
        Assert.False(snapshot.Rules.CharacterAllowed); Assert.False(snapshot.Rules.Disabled);
        Assert.True((snapshot with { Global = global with { Enabled = false } }).Rules.Disabled);
        Assert.DoesNotContain("Rules", JsonSerializer.Serialize(snapshot), StringComparison.Ordinal);
    }

    [Fact]
    public void LegacySendAsPlacementRoundTripsButCannotBeSelectedAsAnExecutionContext()
    {
        var rules = TavernRegexJson.Read("""{"id":"legacy","scriptName":"legacy","findRegex":"x","replaceString":"y","placement":[4,5]}"""u8.ToArray());
        Assert.Equal([4, 5], Assert.Single(TavernRegexJson.Read(TavernRegexJson.Write(rules))).Placement);
        using var runtime = new WhaleDeck.Infrastructure.TavernRegexRuntimeFactory().Create(CancellationToken.None);
        Assert.Equal("TAVERN_REGEX_INVALID", Assert.Throws<ArgumentException>(() => TavernRegex.Apply(new(rules, [], []), "x", new(4), runtime, (text, _) => text, CancellationToken.None)).Message);
    }

    [Fact]
    public void PortableScriptFitsEvenWhenTheOriginalAndTypedReplacementAreStoredTogether()
    {
        var text = new string('x', 800000);
        var input = JsonSerializer.SerializeToUtf8Bytes(new { id = "large", scriptName = "large", findRegex = "/seed/", replaceString = text, placement = (int[])[5] });
        var scripts = TavernRegexJson.Read(input);
        Assert.True(JsonSerializer.SerializeToUtf8Bytes(scripts).Length > TavernRegex.MaximumTextBytes);
        TavernRegexSettingsService.Validate(new(0, true, scripts));
        Assert.Equal(text, Assert.Single(TavernRegexJson.Read(TavernRegexJson.Write(scripts))).ReplaceString);
    }

    [Fact]
    public void IndividuallyBoundedScopesCanBeEvaluatedTogetherWithoutDoublingTheTextLimit()
    {
        var text = new string('x', 600000);
        var first = Script() with { ReplaceString = text };
        var second = Script() with { FindRegex = "/absent/", ReplaceString = text };
        using var runtime = new WhaleDeck.Infrastructure.TavernRegexRuntimeFactory().Create(CancellationToken.None);
        var result = TavernRegex.Apply(new([first], [], [second], CharacterAllowed: true), "seed", new(5), runtime, (value, _) => value, CancellationToken.None);
        Assert.Equal(text, result.Text); Assert.Equal(2, result.Decisions.Length);
    }

    private static TavernRegexScript Script() => new("r", "rule", "/seed/g", "out", [], [5]);
}
