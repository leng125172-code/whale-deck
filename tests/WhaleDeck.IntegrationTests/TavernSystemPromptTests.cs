using System.Reflection;
using System.Text;
using System.Text.Json;
using WhaleDeck.Application.Services;
using WhaleDeck.Infrastructure;

namespace WhaleDeck.IntegrationTests;

[Collection("Tavern regex settings resource budget")]
public sealed class TavernSystemPromptTests
{
    [Fact]
    public void TextMainAndPostHistoryMatchBothActualFixedPreparationBlocksIncludingCallOrder()
    {
        using var fixture = JsonDocument.Parse(Assembly.GetExecutingAssembly().GetManifestResourceStream(
            "WhaleDeck.IntegrationTests.Fixtures.TavernSystemPrompts.upstream.json")!);
        Assert.Equal(576, fixture.RootElement.GetProperty("cases").GetArrayLength());
        foreach (var row in fixture.RootElement.GetProperty("cases").EnumerateArray())
        {
            var input = row.GetProperty("input"); var calls = new List<string[]>();
            string Text(string name) => input.GetProperty(name).GetString()!;
            bool Flag(string name) => input.GetProperty(name).GetBoolean();
            var result = TavernSystemPromptRules.PrepareText(new() { Content = Text("content"), PostHistory = Text("postHistory") },
                Flag("enabled"), Flag("instruct"), Flag("preferMain"), Flag("preferPost"), Text("characterMain"), Text("characterPost"),
                text => { calls.Add(["base", text]); return Chars(text); },
                (text, original) => { calls.Add(["substitute", text, original]); return Chars(text.Replace("{{original}}", original, StringComparison.OrdinalIgnoreCase)); });
            var expected = row.GetProperty("expected");
            Assert.Equal(expected.GetProperty("main").GetString(), result.Main);
            Assert.Equal(expected.GetProperty("postHistory").GetString(), result.PostHistory);
            Assert.True(JsonElement.DeepEquals(expected.GetProperty("calls"), JsonSerializer.SerializeToElement(calls)), row.GetRawText());
        }
        static string Chars(string text) => text.Replace("{{char}}", "角色", StringComparison.Ordinal);
    }

    [Fact]
    public void SystemPresetRoundTripsOpaqueMetadataAndRejectsMalformedClassificationDuplicatesAndBounds()
    {
        var id = Guid.NewGuid();
        var bytes = Encoding.UTF8.GetBytes("""{"name":"System","content":"SYS\n{{char}}","post_history":"END","vendor":{"n":900719925474099312345}}""");
        var preset = TavernTemplatePresetJson.ReadSystemPrompt(id, bytes);
        Assert.Equal("SYS\n{{char}}", preset.Definition.Content);
        var renamed = preset with { Name = "Renamed", Definition = preset.Definition with { PostHistory = "edited" } };
        using var exported = JsonDocument.Parse(TavernTemplatePresetJson.Write(renamed));
        Assert.Equal("900719925474099312345", exported.RootElement.GetProperty("vendor").GetProperty("n").GetRawText());
        Assert.Equal(renamed.Definition, TavernTemplatePresetJson.ReadSystemPrompt(id, TavernTemplatePresetJson.Write(renamed)).Definition);
        foreach (var text in new[] { "{}", "[]", "{", "{\"name\":\"x\",\"content\":null}", "{\"name\":\"x\",\"content\":false}",
            "{\"name\":\"x\",\"story_string\":\"x\"}", "{\"name\":\"x\",\"content\":\"a\",\"content\":\"b\"}", "{\"name\":\"x\",\"content\":\"\\u0000\"}" })
            Assert.Throws<ArgumentException>(() => TavernTemplatePresetJson.ReadSystemPrompt(id, Encoding.UTF8.GetBytes(text)));
        Assert.Equal("TAVERN_TEMPLATE_LIMIT", Assert.Throws<ArgumentException>(() => TavernTemplatePresetJson.ReadSystemPrompt(id,
            new byte[TavernTemplatePresetJson.MaximumBytes + 1])).Message);
        using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
        Assert.Throws<OperationCanceledException>(() => TavernTemplatePresetJson.ReadSystemPrompt(id, bytes, cancelled.Token));
    }

    [Fact]
    public void SystemPreparationRejectsCancellationInvalidTextAndAggregateOutputWithoutCallingDisabledCallbacks()
    {
        Assert.Equal(new("", ""), TavernSystemPromptRules.PrepareText(new(), false, true, true, true, "ROLE", "POST",
            _ => throw new InvalidOperationException("disabled callback"), (_, _) => throw new InvalidOperationException("disabled callback")));
        using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
        Assert.Throws<OperationCanceledException>(() => TavernSystemPromptRules.PrepareText(new(), true, false, false, false, "", "", text => text, (text, _) => text, cancelled.Token));
        Assert.Throws<ArgumentException>(() => TavernSystemPromptRules.PrepareText(new() { Content = new string('x', 65537) }, true, false, false, false, "", "", text => text, (text, _) => text));
        Assert.Throws<ArgumentException>(() => TavernSystemPromptRules.PrepareText(new(), true, false, true, false, "NUL\0", "", text => text, (text, _) => text));
        Assert.Throws<ArgumentException>(() => TavernSystemPromptRules.PrepareText(new(), true, false, false, false, "", "", _ => "NUL\0", (text, _) => text));
        var huge = new string('x', TavernContext.MaximumBytes / 2 + 1);
        Assert.Equal("TAVERN_STORY_LIMIT", Assert.Throws<ArgumentException>(() => TavernSystemPromptRules.PrepareText(new(), true, false, false, false, "", "", _ => huge, (_, _) => huge)).Message);
    }

    [Fact]
    public void TextStoryUsesSeparateSystemSettingsAndCharacterPreferencesWithoutChangingChatPrompts()
    {
        var prompts = new TavernPromptDraft("CHAT MAIN", "CHAT AUX", "CHAT POST", [], true, true);
        var character = new TavernContextCharacter(Guid.NewGuid(), 1, "Role", "DESC", "", "", "", "ROLE {{original}}", "ROLEPOST {{original}}");
        var templates = new TavernTemplateDraft { SystemPromptEnabled = true, SystemPrompt = new() { Content = "TEXT", PostHistory = "END" },
            Context = new() { StoryString = "{{system}}/{{description}}" } };
        var story = new TavernStoryTemplate(new TavernStorySyntaxParser());
        var rendered = story.RenderText(templates, prompts, character, new(Description: "DESC"), text => text,
            (text, original) => TavernPromptOverride.Resolve(true, text, original, TavernContext.MaximumBytes, default), text => text);
        Assert.Equal("ROLE TEXT/DESC\n", rendered.Content); Assert.Equal("ROLEPOST END", rendered.PostHistory);
        Assert.Equal("CHAT MAIN", prompts.Main); Assert.Equal("CHAT POST", prompts.PostHistory);
        var disabled = story.RenderText(templates with { SystemPromptEnabled = false }, prompts, character, new(Description: "DESC"), text => text,
            (text, _) => text, text => text);
        Assert.Equal("/DESC\n", disabled.Content); Assert.Equal("", disabled.PostHistory);
    }
}
