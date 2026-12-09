using System.Text.Json;
using WhaleDeck.Application.Services;

namespace WhaleDeck.IntegrationTests;

public sealed class TavernPromptOverrideTests
{
    [Fact]
    public void OlderSavedConfigurationsKeepBothOptInsDisabled()
    {
        var old = JsonSerializer.Deserialize<TavernPromptDraft>("""
            {"Main":"default","Auxiliary":"","PostHistory":"after","Modules":[]}
            """)!;
        Assert.False(old.PreferCharacterMain);
        Assert.False(old.PreferCharacterPostHistory);
        Assert.Equal("default", old.Main);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("chara_card_v2")]
    [InlineData("chara_card_v3")]
    public void CardFormatsRoundTripRawOverridesWithoutExpandingThem(string? spec)
    {
        var data = JsonSerializer.SerializeToElement(new
        {
            name = "Role",
            description = "",
            personality = "",
            scenario = "",
            first_mes = "",
            mes_example = "",
            system_prompt = "Main {{original}}",
            post_history_instructions = "After {{original}}",
            unknown = "retained"
        });
        var card = spec is null ? data : JsonSerializer.SerializeToElement(new
        {
            spec,
            spec_version = spec == "chara_card_v3" ? "3.0" : "2.0",
            data
        });
        var parsed = TavernCharacterCard.Read(card);
        Assert.Equal(spec == "chara_card_v3", parsed.Version3);
        Assert.Equal("Main {{original}}", parsed.Draft.Metadata!.SystemPrompt);
        Assert.Equal("After {{original}}", parsed.Draft.Metadata.PostHistoryInstructions);
        using var output = JsonDocument.Parse(TavernCharacterCard.Write(parsed.Draft, parsed.SourceJson));
        var fields = output.RootElement.GetProperty("data");
        Assert.Equal("Main {{original}}", fields.GetProperty("system_prompt").GetString());
        Assert.Equal("After {{original}}", fields.GetProperty("post_history_instructions").GetString());
        Assert.Equal("retained", fields.GetProperty("unknown").GetString());
    }

    [Theory]
    [InlineData(false, "override {{original}}", "default", "default")]
    [InlineData(true, "", "default", "default")]
    [InlineData(true, null, "default", "default")]
    [InlineData(true, "role only", "default", "role only")]
    [InlineData(true, "before {{original}} after", "default", "before default after")]
    [InlineData(true, "{{original}}/{{ORIGINAL}}", "default {{original}}", "default {{original}}/default {{original}}")]
    [InlineData(true, "{{original}}", "", "")]
    public void ResolvesOneLevelAndRespectsPreference(bool prefer, string? template, string original, string expected) =>
        Assert.Equal(expected, TavernPromptOverride.Resolve(prefer, template, original, 1024, CancellationToken.None));

    [Fact]
    public void ExpansionIsRejectedBeforeAllocatingAnOversizeRepeatedDefault()
    {
        var error = Assert.Throws<ArgumentException>(() => TavernPromptOverride.Resolve(true,
            string.Concat(Enumerable.Repeat("{{original}}", 1000)), new string('x', 16000), 1024, CancellationToken.None));
        Assert.Equal("TAVERN_PROMPT_OVERRIDE_LIMIT", error.Message);
        Assert.Equal("中中", TavernPromptOverride.Resolve(true, "{{original}}{{original}}", "中", 6, CancellationToken.None));
        Assert.Throws<ArgumentException>(() => TavernPromptOverride.Resolve(true, "{{original}}{{original}}", "中", 5, CancellationToken.None));
        Assert.Throws<ArgumentException>(() => TavernPromptOverride.Resolve(false, null, "中", 2, CancellationToken.None));
    }

    [Fact]
    public void RejectsMalformedTextAndCancellationWithoutEvaluatingOtherMacros()
    {
        foreach (var value in new[] { "\0", "\ud800", "\udc00" })
            Assert.Throws<ArgumentException>(() => TavernPromptOverride.Resolve(true, value, "default", 1024, CancellationToken.None));
        Assert.Equal("{{char}}", TavernPromptOverride.Resolve(true, "{{char}}", "default", 1024, CancellationToken.None));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() => TavernPromptOverride.Resolve(true, "role", "default", 1024, cancellation.Token));
    }
}
