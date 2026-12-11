using System.Globalization;
using System.Reflection;
using System.Text.Json;
using WhaleDeck.Application.Services;
using WhaleDeck.Infrastructure;

namespace WhaleDeck.IntegrationTests;

// Uses the real bounded time runtime; exclude unrelated collection JIT/allocation work.
[Collection("Tavern regex settings resource budget")]
public sealed class TavernIdleTimeMacroTests
{
    [Fact]
    public void IdleSelectionAndLegacyTimestampsMatchPinnedActualFunctions()
    {
        using var fixture = JsonDocument.Parse(Assembly.GetExecutingAssembly()
            .GetManifestResourceStream("WhaleDeck.IntegrationTests.Fixtures.TavernIdleTimeMacros.upstream.json")!);
        var failures = new List<string>(); var count = 0;
        foreach (var group in fixture.RootElement.GetProperty("groups").EnumerateArray())
        {
            var environment = new TavernTimeEnvironment(DateTimeOffset.Parse(group.GetProperty("now").GetString()!, CultureInfo.InvariantCulture),
                group.GetProperty("timeZoneId").GetString()!, group.GetProperty("locale").GetString()!);
            using var formatter = new TavernTimeFormatterFactory().Create(environment, CancellationToken.None);
            foreach (var row in group.GetProperty("cases").EnumerateArray())
            {
                var messages = row.GetProperty("messages").EnumerateArray().Select(message => new TavernIdleTimeMessage(
                    message.GetProperty("isUser").GetBoolean(), message.GetProperty("isSystem").GetBoolean(),
                    message.TryGetProperty("sendDateJson", out var date) ? date.GetString() : null)).ToArray();
                var actual = TavernIdleTimeMacro.Resolve(messages, formatter, CancellationToken.None) ?? "{{idle_duration}}";
                if (actual != row.GetProperty("expected").GetString())
                    failures.Add($"{environment.TimeZoneId}/{environment.Locale}/{row.GetProperty("name").GetString()}: expected {JsonSerializer.Serialize(row.GetProperty("expected").GetString())}, actual {JsonSerializer.Serialize(actual)}");
                var previous = messages.Reverse().Where(message => !message.IsSystem).Skip(1).FirstOrDefault(message => message.IsUser);
                var snapshot = previous is null ? TavernIdleTimeSnapshot.Empty : new TavernIdleTimeSnapshot(Guid.NewGuid(), previous.SendDateJson);
                var captured = TavernIdleTimeMacro.Resolve(snapshot, formatter, CancellationToken.None) ?? "{{idle_duration}}";
                if (captured != row.GetProperty("expected").GetString())
                    failures.Add($"snapshot/{row.GetProperty("name").GetString()}: actual {JsonSerializer.Serialize(captured)}");
                count++;
            }
        }
        Assert.Equal(372, count);
        Assert.True(failures.Count == 0, string.Join("\n", failures.Take(30)));
    }

    [Fact]
    public void IdleHistoryAndMetadataBudgetsAndCancellationStayBounded()
    {
        using var formatter = new TavernTimeFormatterFactory().Create(new(DateTimeOffset.UtcNow, "UTC"), CancellationToken.None);
        Assert.Equal("TAVERN_CONTEXT_LIMIT", Assert.Throws<ArgumentException>(() => TavernIdleTimeMacro.Resolve(
            Enumerable.Repeat(new TavernIdleTimeMessage(false), TavernContext.MaximumMessages + 1).ToArray(), formatter, CancellationToken.None)).Message);
        Assert.Equal("TAVERN_CONTEXT_LIMIT", Assert.Throws<ArgumentException>(() => TavernIdleTimeMacro.Resolve(
            [new(true, SendDateJson: new string('x', TavernContext.MaximumBytes + 1)), new(false)], formatter, CancellationToken.None)).Message);
        using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
        Assert.Throws<OperationCanceledException>(() => TavernIdleTimeMacro.Resolve([new(true), new(false)], formatter, cancelled.Token));
        Assert.Throws<OperationCanceledException>(() => TavernIdleTimeMacro.Resolve(TavernIdleTimeSnapshot.Empty, formatter, cancelled.Token));
        Assert.Equal("TAVERN_CONTEXT_LIMIT", Assert.Throws<ArgumentException>(() => TavernIdleTimeMacro.Resolve(
            new TavernIdleTimeSnapshot(Guid.NewGuid(), new string('x', TavernContext.MaximumBytes + 1)), formatter, CancellationToken.None)).Message);
    }
}
