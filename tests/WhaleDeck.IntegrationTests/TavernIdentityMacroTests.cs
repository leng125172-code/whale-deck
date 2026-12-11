using System.Reflection;
using System.Text.Json;
using WhaleDeck.Application.Services;
using WhaleDeck.Infrastructure;

namespace WhaleDeck.IntegrationTests;

[Collection("Tavern regex settings resource budget")]
public sealed class TavernIdentityMacroTests
{
    [Fact]
    public void IdentityAndCardFieldsMatchThePinnedActualDefaultEngine()
    {
        using var fixture = JsonDocument.Parse(Assembly.GetExecutingAssembly()
            .GetManifestResourceStream("WhaleDeck.IntegrationTests.Fixtures.TavernIdentityMacros.upstream.json")!);
        foreach (var row in fixture.RootElement.GetProperty("cases").EnumerateArray())
        {
            var role = row.GetProperty("role");
            string Read(JsonElement value, string name) => value.TryGetProperty(name, out var field) ? field.GetString()! : "";
            var source = Source(new(Guid.NewGuid(), 1, Read(role, "name"), Read(role, "description"), Read(role, "personality"),
                Read(role, "scenario"), Read(role, "examples"), Read(role, "systemPrompt"), Read(role, "postHistoryInstructions"),
                Read(role, "creatorNotes"), Read(role, "depthPrompt"), Read(role, "cardVersion")));
            source = source with
            {
                Prompts = new(1, TavernPrompts.Empty.Draft with
                {
                    PreferCharacterMain = row.TryGetProperty("preferMain", out var main) && main.GetBoolean(),
                    PreferCharacterPostHistory = row.TryGetProperty("preferPost", out var post) && post.GetBoolean()
                })
            };
            var persona = row.TryGetProperty("persona", out var p)
                ? new TavernPersona(Guid.NewGuid(), Read(p, "name"), "", Read(p, "description"), "prompt", 0, "system") : null;
            var macros = new TavernIdentityMacros(source, persona, CancellationToken.None);
            Assert.True(row.GetProperty("expected").GetString() == macros.Expand(row.GetProperty("text").GetString()!), row.GetProperty("name").GetString());
        }
    }

    [Fact]
    public void ExpansionAndTotalReplacementLimitsRejectInsteadOfTruncating()
    {
        var source = Source(new(Guid.NewGuid(), 1, "role", new string('x', 1024 * 1024), "", "", ""));
        var macros = new TavernIdentityMacros(source, null, CancellationToken.None);
        Assert.Equal("TAVERN_MACRO_LIMIT", Assert.Throws<ArgumentException>(() => macros.Expand(string.Concat(Enumerable.Repeat("{{description}}", 17)))).Message);
        var many = new TavernIdentityMacros(source, null, CancellationToken.None);
        Assert.Equal("TAVERN_MACRO_LIMIT", Assert.Throws<ArgumentException>(() => many.Expand(string.Concat(Enumerable.Repeat("{{user}}", 4097)))).Message);
        var narrow = new TavernIdentityMacros(source, null, CancellationToken.None);
        Assert.Equal("TAVERN_MACRO_LIMIT", Assert.Throws<ArgumentException>(() => narrow.Expand("{{description}}", maximumBytes: TavernPromptOverride.MaximumExpandedBytes)).Message);
        var cumulative = new TavernIdentityMacros(source, null, CancellationToken.None);
        for (var index = 0; index < 127; index++) Assert.Equal(1024 * 1024, cumulative.Expand("{{description}}").Length);
        Assert.Equal("TAVERN_MACRO_LIMIT", Assert.Throws<ArgumentException>(() => cumulative.Expand("{{description}}")).Message);
    }

    [Fact]
    public void SelfReferencesAndUnknownMacrosRemainDataWithoutEvaluationOrUnboundedRecursion()
    {
        var source = Source(new(Guid.NewGuid(), 1, "role", "{{description}}", "", "", ""));
        var macros = new TavernIdentityMacros(source, null, CancellationToken.None);
        var result = macros.Expand("{{description}} {{setvar::x::yes}} {{random::one::two}} <script>alert(1)</script>");
        Assert.True(result is "{{description}} {{setvar::x::yes}} one <script>alert(1)</script>" or
            "{{description}} {{setvar::x::yes}} two <script>alert(1)</script>");
        Assert.True(TavernIdentityMacros.HasUnresolved(result));
    }

    [Fact]
    public void CancellationAndCallerWorkDeadlineApplyDuringExpansion()
    {
        var source = Source(new(Guid.NewGuid(), 1, "role", "description", "", "", ""));
        using var cancellation = new CancellationTokenSource();
        var macros = new TavernIdentityMacros(source, null, cancellation.Token);
        cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() => macros.Expand("{{user}}"));
        var next = new TavernIdentityMacros(source, null, CancellationToken.None);
        Assert.Throws<TimeoutException>(() => next.Expand("{{description}}", () => throw new TimeoutException()));
    }

    [Fact]
    public void SavedMessagesStayLiteralWhilePrimarySecondaryAndAdditionalFieldsUseTheSameSelectedIdentity()
    {
        var persona = new TavernPersona(Guid.NewGuid(), "identity", "", "{{user}} persona", "prompt", 0, "system");
        var source = Source(new(Guid.NewGuid(), 1, "role", "{{char}} knows {{user}}", "", "", ""));
        var book = Guid.NewGuid();
        source = source with
        {
            Personas = new(1, new([persona], persona.Id, null)),
            Messages = [new(Guid.NewGuid(), 1, "user", "{{char}}")],
            WorldBooks = new([new("global", Guid.Empty, 1, [book])], [new(book, 1, new("book", "", [
                new(0, ["{{user}}"], [], "name", ""),
                new(1, ["{{description}}"], ["{{char}}"], "field", "", Source: JsonSerializer.SerializeToElement(new { matchCharacterDescription = true })),
                new(2, ["{{persona}}"], [], "persona", "", Source: JsonSerializer.SerializeToElement(new { matchPersonaDescription = true })),
                new(3, ["{{char}}"], [], "literal history", ""),
                new(4, ["{{getvar::x}}"], [], "dynamic", "")]), DateTimeOffset.UtcNow)], new(1, new(2)))
        };
        using var runtime = new TavernWorldKeywordRuntimeFactory().Create(CancellationToken.None);
        var scan = TavernWorldKeywordScan.Evaluate(source, null, runtime, CancellationToken.None);
        Assert.Equal(["matched", "matched", "matched", "no-match", "requires-macros"], scan.Items.Select(item => item.Status));
        Assert.Equal("{{char}}", Assert.Single(source.Messages).Text);
        Assert.Equal("{{char}} knows {{user}}", source.Character.Description);
    }

    private static TavernContextSource Source(TavernContextCharacter character)
    {
        var now = DateTimeOffset.UtcNow;
        return new(new(Guid.NewGuid(), character.Id, character.Name, "chat", 1, now, now), character, [], 0);
    }
}
