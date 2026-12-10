using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Jint;
using WhaleDeck.Application.Services;

namespace WhaleDeck.IntegrationTests;

public sealed class TavernInstalledTimeCardTests
{
    [Fact]
    public async Task ActualInstalledTimeHelperBuildsAValidCardWithThirtyFourTimeKeys()
    {
        // Execute the checked-in QA fixture initializer itself, not a second copy of its data.
        await using var stream = Assembly.GetExecutingAssembly()
            .GetManifestResourceStream("WhaleDeck.IntegrationTests.Fixtures.TavernInstalledTimeMacros.mjs")!;
        using var reader = new StreamReader(stream);
        var source = await reader.ReadToEndAsync();
        var start = source.IndexOf("  const name = ", StringComparison.Ordinal);
        var end = source.IndexOf("  await page.goto(", start, StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);
        using var engine = new Engine(options => options.LimitMemory(16 * 1024 * 1024)
            .MaxStatements(10000).TimeoutInterval(TimeSpan.FromSeconds(2)));
        var json = engine.Evaluate(source[start..end] + "\nJSON.stringify(card)").AsString();
        using var card = JsonDocument.Parse(json);
        var parsed = TavernCharacterCard.Read(card.RootElement);
        Assert.Equal("实装冻结时间角色", parsed.Draft.Name);
        Assert.Equal("", parsed.Draft.Personality);
        Assert.Equal("", parsed.Draft.Scenario);
        Assert.Equal("", parsed.Draft.ExampleDialogue);
        Assert.False(parsed.Version3);
        using var retained = JsonDocument.Parse(parsed.SourceJson);
        var entries = retained.RootElement.GetProperty("data").GetProperty("character_book").GetProperty("entries");
        Assert.Equal(34, entries.GetArrayLength());
        Assert.Equal(34, entries.EnumerateArray().Select(entry => entry.GetProperty("id").GetInt32()).Distinct().Count());
        Assert.All(entries.EnumerateArray(), entry =>
            Assert.Equal("{{datetimeformat [clock]}}", entry.GetProperty("keys")[0].GetString()));

        // Preserve the original installed failure as a rejected contract case.
        var original = JsonNode.Parse(json)!.AsObject();
        var data = original["data"]!.AsObject();
        data.Remove("personality"); data.Remove("scenario"); data.Remove("mes_example");
        using var malformed = JsonDocument.Parse(original.ToJsonString());
        var error = Assert.Throws<ArgumentException>(() => TavernCharacterCard.Read(malformed.RootElement));
        Assert.Equal("TAVERN_CHARACTER_CARD_INVALID", error.Message);
    }
}
