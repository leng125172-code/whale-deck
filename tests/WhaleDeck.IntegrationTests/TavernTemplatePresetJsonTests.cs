using System.Text;
using System.Text.Json;
using System.Reflection;
using WhaleDeck.Application.Services;

namespace WhaleDeck.IntegrationTests;

public sealed class TavernTemplatePresetJsonTests
{
    [Fact]
    public void PortablePresetMigrationsMatchBothActualFixedUpstreamFunctions()
    {
        using var fixture = JsonDocument.Parse(Assembly.GetExecutingAssembly().GetManifestResourceStream(
            "WhaleDeck.IntegrationTests.Fixtures.TavernTemplatePresets.upstream.json")!);
        var cases = fixture.RootElement.GetProperty("cases"); Assert.Equal(120, cases.GetArrayLength());
        foreach (var row in cases.EnumerateArray())
        {
            var bytes = Encoding.UTF8.GetBytes(row.GetProperty("input").GetRawText()); var id = Guid.NewGuid();
            var exported = row.GetProperty("kind").GetString() == "context"
                ? TavernTemplatePresetJson.Write(TavernTemplatePresetJson.ReadContext(id, bytes))
                : TavernTemplatePresetJson.Write(TavernTemplatePresetJson.ReadInstruct(id, bytes));
            using var output = JsonDocument.Parse(exported);
            foreach (var field in row.GetProperty("expected").EnumerateObject())
                Assert.True(output.RootElement.TryGetProperty(field.Name, out var actual) && JsonElement.DeepEquals(field.Value, actual),
                    field.Name + ": " + row.GetRawText());
        }
    }

    [Fact]
    public void LegacyContextAddsAnchorsOnceMapsNumericRolesAndPreservesOpaqueMetadata()
    {
        var bytes = Encoding.UTF8.GetBytes("""{"name":"Legacy","story_string":"HEAD {{description}} {{trim}}TAIL","story_string_role":2,"vendor":{"nested":[true,42,"private"]}}""");
        var preset = TavernTemplatePresetJson.ReadContext(Guid.NewGuid(), bytes);
        Assert.Equal("assistant", preset.Definition.StoryStringRole); Assert.False(preset.Definition.UseStopStrings);
        Assert.Contains("{{#if anchorBefore}}{{anchorBefore}}\n{{/if}}{{description}}", preset.Definition.StoryString, StringComparison.Ordinal);
        Assert.Contains("{{#if anchorAfter}}{{anchorAfter}}\n{{/if}}{{trim}}TAIL", preset.Definition.StoryString, StringComparison.Ordinal);
        var renamed = preset with { Name = "Renamed", Definition = preset.Definition with { StoryStringRole = "user", ChatStart = "NEW" } };
        var exported = TavernTemplatePresetJson.Write(renamed);
        using var row = JsonDocument.Parse(exported);
        Assert.Equal(1, row.RootElement.GetProperty("story_string_role").GetInt32()); Assert.Equal("NEW", row.RootElement.GetProperty("chat_start").GetString());
        Assert.Equal("Renamed", row.RootElement.GetProperty("name").GetString());
        Assert.Equal(42, row.RootElement.GetProperty("vendor").GetProperty("nested")[1].GetInt32());
        Assert.Equal(renamed.Definition, TavernTemplatePresetJson.ReadContext(preset.Id, exported).Definition);
        using var original = JsonDocument.Parse(preset.Source!);
        Assert.False(original.RootElement.TryGetProperty("chat_start", out _));
    }
    [Fact]
    public void InstructLegacyFieldsOverrideCanonicalFieldsAndExportCannotReapplyObsoleteValues()
    {
        var bytes = Encoding.UTF8.GetBytes("""{"name":"Legacy","input_sequence":"I","output_suffix":"old","separator_sequence":"legacy","names":false,"names_force_groups":true,"names_behavior":"always","activation_regex":"/model/i","bind_to_context":true,"system_sequence_prefix":"obsolete","vendor":{"x":1}}""");
        var preset = TavernTemplatePresetJson.ReadInstruct(Guid.NewGuid(), bytes);
        Assert.Equal("legacy", preset.Definition.OutputSuffix); Assert.Equal("force", preset.Definition.NamesBehavior);
        var edited = preset with { Definition = preset.Definition with { OutputSuffix = "edited", NamesBehavior = "none" } };
        using var row = JsonDocument.Parse(TavernTemplatePresetJson.Write(edited));
        Assert.False(row.RootElement.TryGetProperty("separator_sequence", out _)); Assert.False(row.RootElement.TryGetProperty("names", out _));
        Assert.False(row.RootElement.TryGetProperty("system_sequence_prefix", out _));
        Assert.Equal("/model/i", row.RootElement.GetProperty("activation_regex").GetString()); Assert.True(row.RootElement.GetProperty("bind_to_context").GetBoolean());
        Assert.Equal("edited", row.RootElement.GetProperty("output_suffix").GetString());
        Assert.Equal("none", TavernTemplatePresetJson.ReadInstruct(preset.Id, Encoding.UTF8.GetBytes(row.RootElement.GetRawText())).Definition.NamesBehavior);
    }
    [Fact]
    public void PortablePresetsRejectMalformedDuplicatesNullMetadataAndWrongClassification()
    {
        foreach (var text in new[] { "[]", "{}", "{", "{\"name\":\"a\",\"story_string\":\"x\",\"name\":\"b\"}",
            "{\"name\":\"a\",\"story_string\":\"x\",\"story_string_role\":\"system\"}",
            "{\"name\":\"a\",\"story_string\":\"x\",\"vendor\":{\"x\":1,\"x\":2}}",
            "{\"name\":\"a\",\"story_string\":\"x\",\"vendor\":\"\\u0000\"}", "{\"name\":\"a\",\"input_sequence\":\"x\"}" })
            Assert.Equal("TAVERN_TEMPLATE_INVALID", Assert.Throws<ArgumentException>(() => TavernTemplatePresetJson.ReadContext(Guid.NewGuid(), Encoding.UTF8.GetBytes(text))).Message);
        Assert.Throws<ArgumentException>(() => TavernTemplatePresetJson.ReadInstruct(Guid.NewGuid(), Encoding.UTF8.GetBytes("""{"name":"x","input_sequence":false}""")));
    }
    [Fact]
    public void PresetByteDepthAndCancellationLimitsRejectWithoutPartialData()
    {
        Assert.Equal("TAVERN_TEMPLATE_LIMIT", Assert.Throws<ArgumentException>(() => TavernTemplatePresetJson.ReadContext(Guid.NewGuid(), new byte[TavernTemplatePresetJson.MaximumBytes + 1])).Message);
        using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
        Assert.Throws<OperationCanceledException>(() => TavernTemplatePresetJson.ReadContext(Guid.NewGuid(), Encoding.UTF8.GetBytes("{}"), cancelled.Token));
        var nested = "{\"name\":\"x\",\"story_string\":\"x\",\"vendor\":" + new string('[', 35) + "0" + new string(']', 35) + "}";
        Assert.Throws<ArgumentException>(() => TavernTemplatePresetJson.ReadContext(Guid.NewGuid(), Encoding.UTF8.GetBytes(nested)));
    }
}
