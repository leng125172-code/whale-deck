using System.Reflection;
using System.Text.Json;
using WhaleDeck.Application.Services;

namespace WhaleDeck.IntegrationTests;

public sealed class TavernLegacySystemPromptTests
{
    [Fact]
    public void ExplicitExtractionMatchesTheActualPinnedTemplateMigrationSaveWithoutDeletingItsSource()
    {
        using var fixture = JsonDocument.Parse(Assembly.GetExecutingAssembly().GetManifestResourceStream(
            "WhaleDeck.IntegrationTests.Fixtures.TavernLegacySystemPrompt.upstream.json")!);
        var cases = fixture.RootElement.GetProperty("cases"); Assert.Equal(16, cases.GetArrayLength());
        var compared = 0;
        foreach (var row in cases.EnumerateArray())
        {
            var saved = row.GetProperty("expected").GetProperty("saved");
            if (saved.GetArrayLength() == 0) continue; // A declined popup performs no migration request in WhaleDeck.
            var source = row.GetProperty("input").GetProperty("template").GetRawText();
            var preset = new TavernInstructPreset(Guid.NewGuid(), "Legacy", new(), source);
            var result = TavernTemplateSettingsService.ExtractLegacySystemPrompt(preset, Guid.NewGuid(), "[Migrated] Legacy");
            using var exported = JsonDocument.Parse(TavernTemplatePresetJson.Write(result));
            foreach (var field in saved[0].EnumerateObject())
                Assert.True(JsonElement.DeepEquals(field.Value, exported.RootElement.GetProperty(field.Name)));
            Assert.Equal("", result.Definition.PostHistory); Assert.Equal(source, preset.Source); compared++;
        }
        Assert.Equal(6, compared);
    }

    [Fact]
    public void ExtractionRejectsMissingEmptyNonStringDuplicateAndInvalidUnicodeBeforeReturningAPreset()
    {
        foreach (var source in new[] { "{}", "{\"system_prompt\":\"\"}", "{\"system_prompt\":null}",
            "{\"system_prompt\":true}", "{\"system_prompt\":42}", "{\"system_prompt\":[]}",
            "{\"system_prompt\":\"x\",\"system_prompt\":\"y\"}", "{\"system_prompt\":\"\\u0000\"}",
            "{\"system_prompt\":\"\\uD800\"}" })
            Assert.Equal("TAVERN_TEMPLATE_INVALID", Assert.Throws<ArgumentException>(() =>
                TavernTemplateSettingsService.ExtractLegacySystemPrompt(new(Guid.NewGuid(), "Legacy", new(), source),
                    Guid.NewGuid(), "Migrated")).Message);
        Assert.Throws<ArgumentException>(() => TavernTemplateSettingsService.ExtractLegacySystemPrompt(
            new(Guid.NewGuid(), "Legacy", new()), Guid.NewGuid(), "Migrated"));
    }

    [Fact]
    public void ExtractionRetainsLiteralWhitespaceAndMacrosHonorsByteLimitsAndNeverRunsUploadedCode()
    {
        const string content = " \r\n{{char}} {{original}} <script>private()</script> 🤍 ";
        var source = JsonSerializer.Serialize(new { system_prompt = content, vendor = new { n = "900719925474099312345" } });
        var input = new TavernInstructPreset(Guid.NewGuid(), "Source", new(), source);
        Assert.Equal(content, TavernTemplateSettingsService.ExtractLegacySystemPrompt(input, Guid.NewGuid(), "New").Definition.Content);
        Assert.Equal(source, input.Source);
        var oversized = input with { Source = JsonSerializer.Serialize(new { system_prompt = new string('汉', 22000) }) };
        Assert.Equal("TAVERN_TEMPLATE_LIMIT", Assert.Throws<ArgumentException>(() =>
            TavernTemplateSettingsService.ExtractLegacySystemPrompt(oversized, Guid.NewGuid(), "New")).Message);
        using var cancel = new CancellationTokenSource(); cancel.Cancel();
        Assert.Throws<OperationCanceledException>(() => TavernTemplateSettingsService.ExtractLegacySystemPrompt(input, Guid.NewGuid(), "New", cancel.Token));
        Assert.Throws<ArgumentException>(() => TavernTemplateSettingsService.ExtractLegacySystemPrompt(input, Guid.Empty, "New"));
        Assert.Throws<ArgumentException>(() => TavernTemplateSettingsService.ExtractLegacySystemPrompt(input, Guid.NewGuid(), " "));
    }
}
