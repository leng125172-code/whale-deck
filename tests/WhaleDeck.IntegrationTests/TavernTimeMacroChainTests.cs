using System.Globalization;
using System.Reflection;
using System.Text.Json;
using WhaleDeck.Application.Services;
using WhaleDeck.Infrastructure;

namespace WhaleDeck.IntegrationTests;

// Uses the real bounded time runtime; exclude unrelated collection JIT/allocation work.
[Collection("Tavern regex settings resource budget")]
public sealed class TavernTimeMacroChainTests
{
    [Fact]
    public void SharedTimePassesMatchSeventeenActualPinnedFunctionsAcrossMixedSyntax()
    {
        using var fixture = JsonDocument.Parse(Assembly.GetExecutingAssembly()
            .GetManifestResourceStream("WhaleDeck.IntegrationTests.Fixtures.TavernTimeMacroChain.upstream.json")!);
        var failures = new List<string>(); var count = 0;
        foreach (var group in fixture.RootElement.GetProperty("groups").EnumerateArray())
        {
            var environment = new TavernTimeEnvironment(DateTimeOffset.Parse(group.GetProperty("now").GetString()!, CultureInfo.InvariantCulture),
                group.GetProperty("timeZoneId").GetString()!, group.GetProperty("locale").GetString()!);
            using var formatter = new TavernTimeFormatterFactory().Create(environment, CancellationToken.None);
            foreach (var row in group.GetProperty("cases").EnumerateArray())
            {
                var source = Source();
                source = source with { Character = source.Character with { Name = Text("char", "角色"), Description = Text("description", "") } };
                var messages = row.TryGetProperty("messages", out var history) ? history.EnumerateArray().ToArray() : [];
                var saved = messages.Select(message => new TavernHistoryMacroMessage(message.GetProperty("isUser").GetBoolean() ? "user" : "character",
                    message.GetProperty("text").GetString()!, message.TryGetProperty("isSystem", out var system) && system.GetBoolean())).ToArray();
                var selected = messages.Reverse().Where(message => !message.TryGetProperty("isSystem", out var system) || !system.GetBoolean())
                    .Skip(1).Cast<JsonElement?>().FirstOrDefault(message => message!.Value.GetProperty("isUser").GetBoolean());
                var idle = selected.HasValue ? new TavernIdleTimeSnapshot(Guid.NewGuid(),
                    selected.Value.TryGetProperty("sendDateJson", out var date) ? date.GetString() : null) : TavernIdleTimeSnapshot.Empty;
                source = source with { HistoryMacros = TavernHistoryMacros.Read(saved, CancellationToken.None), IdleTime = idle };
                var persona = new TavernPersona(Guid.NewGuid(), Text("user", "旅人"), "", "", "prompt", 0, "system");
                var macros = new TavernIdentityMacros(source, persona, CancellationToken.None, time: formatter);
                var actual = macros.Expand(row.GetProperty("text").GetString()!, transform:
                    row.TryGetProperty("escape", out var escape) && escape.GetBoolean() ? TavernRegex.EscapeMacro : null);
                if (row.GetProperty("expected").GetString() != actual)
                    failures.Add($"{environment.TimeZoneId}/{environment.Locale}/{row.GetProperty("name").GetString()}: expected {JsonSerializer.Serialize(row.GetProperty("expected").GetString())}, actual {JsonSerializer.Serialize(actual)}");
                count++;
                string Text(string key, string fallback) => row.TryGetProperty(key, out var value) ? value.GetString()! : fallback;
            }
        }
        Assert.Equal(1000, count);
        Assert.True(failures.Count == 0, string.Join('\n', failures.Take(100)));
    }

    [Fact]
    public void TimePassesShareGlobalBudgetsAndNeverInventMissingOperationOrHistory()
    {
        const string raw = "{{time}}|{{date}}|{{weekday}}|{{isotime}}|{{isodate}}|{{idle_duration}}";
        var missing = new TavernIdentityMacros(Source(), null, CancellationToken.None);
        Assert.Equal(raw, missing.Expand(raw)); Assert.False(missing.UsedTimeMacro);
        using var formatter = new TavernTimeFormatterFactory().Create(new(DateTimeOffset.UnixEpoch, "UTC"), CancellationToken.None);
        var noHistory = new TavernIdentityMacros(Source(), null, CancellationToken.None, time: formatter);
        Assert.Equal("{{idle_duration}}", noHistory.Expand("{{idle_duration}}")); Assert.False(noHistory.UsedTimeMacro);
        var empty = new TavernIdentityMacros(Source() with { IdleTime = TavernIdleTimeSnapshot.Empty }, null, CancellationToken.None, time: formatter);
        Assert.Equal("just now", empty.Expand("{{idle_duration}}")); Assert.True(empty.UsedTimeMacro);
        var many = new TavernIdentityMacros(Source(), null, CancellationToken.None, time: formatter);
        Assert.Equal("TAVERN_MACRO_LIMIT", Assert.Throws<ArgumentException>(() => many.Expand(string.Concat(Enumerable.Repeat("{{time}}", 4097)))).Message);
        var cumulative = new TavernIdentityMacros(Source(), null, CancellationToken.None, time: formatter);
        cumulative.Expand(string.Concat(Enumerable.Repeat("{{date}}", 2048)));
        Assert.Equal("TAVERN_MACRO_LIMIT", Assert.Throws<ArgumentException>(() => cumulative.Expand(string.Concat(Enumerable.Repeat("{{isotime}}", 2049)))).Message);
        Assert.Equal("TAVERN_MACRO_LIMIT", Assert.Throws<ArgumentException>(() => new TavernIdentityMacros(Source(), null, CancellationToken.None, time: formatter)
            .Expand("{{datetimeformat [an-expanded-value]}}", maximumBytes: 40, transform: value => new string('x', value.Length * 10))).Message);
        var checks = 0; using var cancellation = new CancellationTokenSource();
        var cancelled = new TavernIdentityMacros(Source(), null, cancellation.Token, time: formatter);
        Assert.Throws<OperationCanceledException>(() => cancelled.Expand("{{datetimeformat " + new string(' ', 20000) + "YYYY}}", () =>
        { if (++checks == 5) cancellation.Cancel(); }));
    }

    private static TavernContextSource Source()
    {
        var role = Guid.Parse("8d5b5c39-8d2f-4918-9206-66fcaad66815");
        var chat = Guid.Parse("b0287277-1471-477e-bec1-68252b9cbdb4");
        return new(new(chat, role, "角色", "chat", 1, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch),
            new(role, 1, "角色", "", "", "", ""), [], 0, ChoiceSeed: "314159");
    }
}
