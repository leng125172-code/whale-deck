using WhaleDeck.Application.Services;

namespace WhaleDeck.IntegrationTests;

public sealed class TavernTemplateSettingsTests
{
    [Fact]
    public void TemplateConfigurationRejectsDanglingDuplicateCrossKindIdsAndInvalidFields()
    {
        var id = Guid.NewGuid(); var draft = new TavernTemplateDraft
        {
            ContextPresets = [new(id, "A", new())], ContextPresetId = id
        };
        TavernTemplateSettingsService.Validate(draft);
        Assert.Throws<ArgumentException>(() => TavernTemplateSettingsService.Validate(draft with { ContextPresetId = Guid.NewGuid() }));
        Assert.Throws<ArgumentException>(() => TavernTemplateSettingsService.Validate(draft with { InstructPresets = [new(id, "B", new())] }));
        Assert.Throws<ArgumentException>(() => TavernTemplateSettingsService.Validate(draft with { ContextPresets = [new(id, "A", new()), new(Guid.NewGuid(), "A", new())] }));
        Assert.Throws<ArgumentException>(() => TavernTemplateSettingsService.Validate(draft with { ContextPresets = [new(id, "\n", new())] }));
        Assert.Throws<ArgumentException>(() => TavernTemplateSettingsService.Validate(draft with { Context = new() { StoryStringRole = "owner" } }));
        Assert.Throws<ArgumentException>(() => TavernTemplateSettingsService.Validate(draft with { Context = new() { StoryStringDepth = 10001 } }));
        Assert.Throws<ArgumentException>(() => TavernTemplateSettingsService.Validate(draft with { Instruct = new() { NamesBehavior = "invalid" } }));
        Assert.Throws<ArgumentException>(() => TavernTemplateSettingsService.Validate(draft with { Context = new() { StoryString = "\ud800" } }));
        Assert.Throws<ArgumentException>(() => TavernTemplateSettingsService.Validate(draft with { ContextPresets = null! }));
        Assert.Throws<ArgumentException>(() => TavernTemplateSettingsService.Validate(draft with { Context = new() { StoryString = "NUL\0" } }));
        Assert.Throws<ArgumentException>(() => TavernTemplateSettingsService.Validate(draft with { Instruct = new() { InputSequence = "NUL\0" } }));
    }
    [Fact]
    public void TemplateConfigurationBoundsUtf8TotalRetainedPresetsAndCancellation()
    {
        var draft = new TavernTemplateDraft { Context = new() { ChatStart = new string('中', 30000) } };
        Assert.Throws<ArgumentException>(() => TavernTemplateSettingsService.Validate(draft));
        var presets = Enumerable.Range(0, 65).Select(i => new TavernContextPreset(Guid.NewGuid(), i.ToString(System.Globalization.CultureInfo.InvariantCulture), new())).ToArray();
        Assert.Throws<ArgumentException>(() => TavernTemplateSettingsService.Validate(new() { ContextPresets = presets }));
        var large = new string('x', 60000);
        var budget = Enumerable.Range(0, 8).Select(i => new TavernContextPreset(Guid.NewGuid(), i.ToString(System.Globalization.CultureInfo.InvariantCulture),
            new() { StoryString = large, ChatStart = large, ExampleSeparator = large })).ToArray();
        Assert.Equal("TAVERN_TEMPLATE_LIMIT", Assert.Throws<ArgumentException>(() => TavernTemplateSettingsService.Validate(new() { ContextPresets = budget })).Message);
        using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
        Assert.Throws<OperationCanceledException>(() => TavernTemplateSettingsService.Validate(new(), cancelled.Token));
    }
}
