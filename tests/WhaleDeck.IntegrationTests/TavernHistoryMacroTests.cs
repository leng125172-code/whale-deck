using System.Reflection;
using System.Text.Json;
using WhaleDeck.Application.Services;

namespace WhaleDeck.IntegrationTests;

public sealed class TavernHistoryMacroTests
{
    [Fact]
    public void PersistedHistoryMatchesThePinnedActualMacroFunctions()
    {
        using var fixture = JsonDocument.Parse(Assembly.GetExecutingAssembly()
            .GetManifestResourceStream("WhaleDeck.IntegrationTests.Fixtures.TavernHistoryMacros.upstream.json")!);
        foreach (var row in fixture.RootElement.GetProperty("cases").EnumerateArray())
        {
            var messages = row.GetProperty("messages").EnumerateArray().Select(message =>
            {
                var present = message.TryGetProperty("swipe_id", out var id);
                int? index = present && id.ValueKind == JsonValueKind.Number && id.TryGetInt32(out var value) ? value : null;
                return new TavernHistoryMacroMessage(message.GetProperty("is_user").GetBoolean() ? "user" : "character",
                    message.GetProperty("mes").GetString()!, message.TryGetProperty("is_system", out var system) && system.GetBoolean(),
                    message.TryGetProperty("swipes", out var swipes) && swipes.ValueKind == JsonValueKind.Array ? swipes.GetArrayLength() : null,
                    index, present && id.ValueKind == JsonValueKind.Null, present && id.ValueKind != JsonValueKind.Null && index is null);
            }).ToArray();
            var macros = new TavernIdentityMacros(Source(TavernHistoryMacros.Read(messages, CancellationToken.None)), null, CancellationToken.None);
            Assert.True(row.GetProperty("expected").GetString() == macros.Expand(row.GetProperty("text").GetString()!), row.GetProperty("name").GetString());
        }
    }

    [Fact]
    public void UnavailableViewportGenerationAndOpaqueSwipeStateStayUnresolved()
    {
        var snapshot = TavernHistoryMacros.Read([new("user", "private", SwipeUnsupported: true)], CancellationToken.None);
        var macros = new TavernIdentityMacros(Source(snapshot), null, CancellationToken.None);
        const string unavailable = "{{lastMessage}} {{currentSwipeId}} {{firstIncludedMessageId}} {{firstDisplayedMessageId}} {{lastGenerationType}}";
        Assert.Equal(unavailable, macros.Expand(unavailable));
        Assert.True(TavernIdentityMacros.HasUnresolved(unavailable));
        var noSnapshot = new TavernIdentityMacros(Source(null), null, CancellationToken.None);
        Assert.Equal("{{lastMessage}}", noSnapshot.Expand("{{lastMessage}}"));
    }

    [Fact]
    public void HistoryExpansionSharesCancellationByteReplacementAndEscapingLimits()
    {
        using var cancel = new CancellationTokenSource(); cancel.Cancel();
        Assert.Throws<OperationCanceledException>(() => TavernHistoryMacros.Read([new("user", "x")], cancel.Token));
        Assert.Throws<ArgumentException>(() => TavernHistoryMacros.Read(Enumerable.Repeat(new TavernHistoryMacroMessage("user", ""), 10001).ToArray(), CancellationToken.None));
        Assert.Throws<ArgumentException>(() => TavernHistoryMacros.Read([new("user", new string('x', TavernContext.MaximumBytes + 1))], CancellationToken.None));
        var snapshot = TavernHistoryMacros.Read([new("user", "a+b")], CancellationToken.None);
        var macros = new TavernIdentityMacros(Source(snapshot), null, CancellationToken.None);
        Assert.Equal("a\\+b", macros.Expand("{{lastMessage}}", transform: TavernRegex.EscapeMacro));
        var longSnapshot = TavernHistoryMacros.Read([new("user", new string('x', 128))], CancellationToken.None);
        var large = new TavernIdentityMacros(Source(longSnapshot), null, CancellationToken.None);
        Assert.Equal("TAVERN_MACRO_LIMIT", Assert.Throws<ArgumentException>(() => large.Expand("{{lastMessage}}", maximumBytes: 64)).Message);
    }

    private static TavernContextSource Source(TavernHistoryMacroSnapshot? snapshot)
    {
        var character = new TavernContextCharacter(Guid.NewGuid(), 1, "角色", "", "", "", "");
        var now = DateTimeOffset.UtcNow;
        return new(new(Guid.NewGuid(), character.Id, character.Name, "chat", 1, now, now), character, [], 0, HistoryMacros: snapshot);
    }
}
