using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using WhaleDeck.Application.Services;

namespace WhaleDeck.IntegrationTests;

public sealed class TavernCharacterRegexTests
{
    [Fact]
    public void LegacyIdsAreStableWithoutMutatingTheCardAndOpaqueFieldsSurviveProjection()
    {
        const string source = """{"spec":"chara_card_v3","spec_version":"3.0","data":{"extensions":{"other":{"keep":true},"regex_scripts":[{"scriptName":"legacy","findRegex":"/seed/g","replaceString":"{{char}}:$0","placement":[5],"vendor":{"text":"<img src=x onerror=alert(1)>"}}]},"rootOpaque":null}}""";
        var first = Assert.Single(TavernCharacterCard.ReadRegex(source)!);
        Assert.Equal(first.Id, Assert.Single(TavernCharacterCard.ReadRegex(source)!).Id);
        Assert.StartsWith("embedded-", first.Id, StringComparison.Ordinal);
        Assert.DoesNotContain("embedded-", source, StringComparison.Ordinal);
        var draft = new TavernCharacterDraft("role", "description", "", "", "greeting", [], "");
        var retained = TavernCharacterCard.WithRegex(draft, source, [first with { ReplaceString = "edited" }]);
        using var exported = JsonDocument.Parse(TavernCharacterCard.Write(draft, retained));
        var data = exported.RootElement.GetProperty("data"); var extensions = data.GetProperty("extensions");
        Assert.True(extensions.GetProperty("other").GetProperty("keep").GetBoolean());
        Assert.Equal(JsonValueKind.Null, data.GetProperty("rootOpaque").ValueKind);
        Assert.Equal("edited", extensions.GetProperty("regex_scripts")[0].GetProperty("replaceString").GetString());
        Assert.Equal("<img src=x onerror=alert(1)>", extensions.GetProperty("regex_scripts")[0].GetProperty("vendor").GetProperty("text").GetString());
        Assert.Equal(first.Id, Assert.Single(TavernCharacterCard.ReadRegex(retained)!).Id);
        Assert.Equal("role", data.GetProperty("name").GetString());
    }

    [Fact]
    public void RegexHasItsOwnBoundedMetadataAllowanceWithoutEnlargingOtherOpaqueMetadata()
    {
        var draft = new TavernCharacterDraft("large", "", "", "", "", [], "");
        var script = new TavernRegexScript("large", "large", "/seed/", new string('x', 800000), [], [5]);
        var retained = TavernCharacterCard.WithRegex(draft, null, [script]);
        Assert.True(Encoding.UTF8.GetByteCount(retained) > 512 * 1024);
        var exported = TavernCharacterCard.Write(draft, retained);
        using var doc = JsonDocument.Parse(exported);
        Assert.Equal(800000, Assert.Single(TavernCharacterCard.ReadRegex(TavernCharacterCard.Read(doc.RootElement).SourceJson)!).ReplaceString.Length);
        var opaque = JsonNode.Parse(TavernCharacterCard.Write(draft, null))!.AsObject();
        opaque["data"]!["vendor"] = new string('x', 512 * 1024);
        using var invalid = JsonDocument.Parse(opaque.ToJsonString());
        Assert.Equal("TAVERN_CHARACTER_CARD_METADATA_TOO_LARGE", Assert.Throws<ArgumentException>(() => TavernCharacterCard.Read(invalid.RootElement)).Message);
    }

    [Fact]
    public void MissingAndEmptyCardRulesAreDistinctAndInvalidStructuresRejectEntirely()
    {
        Assert.Null(TavernCharacterCard.ReadRegex(null));
        Assert.Null(TavernCharacterCard.ReadRegex("{}"));
        Assert.Empty(TavernCharacterCard.ReadRegex("""{"extensions":{"regex_scripts":[]}}""")!);
        Assert.Empty(TavernCharacterCard.ReadRegex("""{"extensions":{"regex_scripts":null}}""")!);
        foreach (var rules in new[] { "{}", "[null]", "[{\"scriptName\":\"x\",\"placement\":[99]}]" })
            Assert.Equal("TAVERN_REGEX_INVALID", Assert.Throws<ArgumentException>(() => TavernCharacterCard.ReadRegex("{\"extensions\":{\"regex_scripts\":" + rules + "}}")).Message);
    }
}
