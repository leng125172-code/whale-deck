using System.Globalization;
using System.Reflection;
using System.Text.Json;
using WhaleDeck.Application.Services;

namespace WhaleDeck.IntegrationTests;

public sealed class TavernWorldTimedTests
{
    [Fact]
    public void MessageTimelinesMatchTheUnchangedPinnedTimedEffectsClass()
    {
        using var fixture = JsonDocument.Parse(Assembly.GetExecutingAssembly()
            .GetManifestResourceStream("WhaleDeck.IntegrationTests.Fixtures.TavernWorldTimed.upstream.json")!);
        foreach (var row in fixture.RootElement.GetProperty("cases").EnumerateArray())
        {
            var state = row.TryGetProperty("initial", out var initial) ? Read(initial.GetProperty("timedWorldInfo")) : TavernWorldTimedState.Empty;
            var expected = row.GetProperty("expected").EnumerateArray().ToArray(); var index = 0;
            foreach (var step in row.GetProperty("steps").EnumerateArray())
            {
                int Number(JsonElement e, string name) => e.TryGetProperty(name, out var value) ? value.GetInt32() : 0;
                var entries = step.GetProperty("entries").EnumerateArray().Select(entry => new TavernWorldTimedEntry(
                    Key((entry.TryGetProperty("world", out var world) ? world.GetString() : "b0") + "." + Number(entry, "uid")),
                    entry.TryGetProperty("hash", out var hash) ? hash.GetString()! : new string('a', 64),
                    Number(entry, "sticky"), Number(entry, "cooldown"), Number(entry, "delay"))).ToArray();
                var prior = state; var original = JsonSerializer.Serialize(prior);
                var attempt = new TavernWorldTimedEffects(step.GetProperty("count").GetInt32(), entries, state,
                    CancellationToken.None, step.TryGetProperty("dry", out var dry) && dry.GetBoolean());
                foreach (var fact in expected[index].GetProperty("facts").EnumerateArray())
                    Assert.Equal(new(fact.GetProperty("sticky").GetBoolean(), fact.GetProperty("cooldown").GetBoolean(),
                        fact.GetProperty("delayed").GetBoolean()), attempt.Facts[Key(fact.GetProperty("key").GetString()!)]);
                Assert.Equal(entries.Length, attempt.Facts.Count);
                state = attempt.Complete(step.TryGetProperty("selected", out var selected)
                    ? selected.EnumerateArray().Select(value => Key(value.GetString()!)) : []);
                var wanted = Read(expected[index++].GetProperty("state"));
                Assert.Equal(wanted.Sticky.OrderBy(item => item.Key.BookId).ThenBy(item => item.Key.Uid),
                    state.Sticky.OrderBy(item => item.Key.BookId).ThenBy(item => item.Key.Uid));
                Assert.Equal(wanted.Cooldown.OrderBy(item => item.Key.BookId).ThenBy(item => item.Key.Uid),
                    state.Cooldown.OrderBy(item => item.Key.BookId).ThenBy(item => item.Key.Uid));
                Assert.Equal(original, JsonSerializer.Serialize(prior));
            }
        }
    }

    [Theory]
    [InlineData(-1, 1, 1, 1)]
    [InlineData(int.MaxValue - 1000000 + 1, 1, 1, 1)]
    [InlineData(1, -1, 1, 1)]
    [InlineData(1, 1000001, 1, 1)]
    [InlineData(1, 1, -1, 1)]
    [InlineData(1, 1, 1, 1000001)]
    public void InvalidCountsAndDurationsReject(int count, int sticky, int cooldown, int delay) =>
        Assert.Equal("TAVERN_WORLD_TIMED_INVALID", Assert.Throws<ArgumentException>(() =>
            new TavernWorldTimedEffects(count, [Entry(sticky, cooldown, delay)], TavernWorldTimedState.Empty, CancellationToken.None)).Message);

    [Theory]
    [InlineData(0)]
    [InlineData(10001)]
    [InlineData(1000000)]
    [InlineData(int.MaxValue - 1000000)]
    public void LargeCountersUseBoundedMetadataWithoutAllocatingAChatArray(int count)
    {
        var entry = Entry(1000000, 1, 0);
        var attempt = new TavernWorldTimedEffects(count, [entry], TavernWorldTimedState.Empty, CancellationToken.None);
        var result = attempt.Complete([entry.Key]); Assert.Equal(count + 1000000, Assert.Single(result.Sticky).End);
    }

    [Fact]
    public void EffectsAreDetachedAndRepeatedCompletionDoesNotExtendOrMutateTheAttempt()
    {
        var entry = Entry(3, 5, 0);
        var active = new TavernWorldTimedEffect(entry.Key, entry.Fingerprint, 1, 4);
        var input = new TavernWorldTimedState([active], []);
        var attempt = new TavernWorldTimedEffects(2, [entry], input, CancellationToken.None);
        input.Sticky[0] = active with { End = 2 };
        var first = attempt.Complete([entry.Key]);
        Assert.Equal(4, Assert.Single(first.Sticky).End);
        first.Sticky[0] = active with { End = 3 };
        Assert.Equal(4, Assert.Single(attempt.Complete([entry.Key]).Sticky).End);
        Assert.True(attempt.Facts[entry.Key].Sticky);
        Assert.Throws<NotSupportedException>(() => ((IDictionary<TavernWorldEntryKey, TavernWorldTimedFact>)attempt.Facts)[entry.Key] = new());
    }

    [Fact]
    public void DuplicateUnknownMalformedAndCancelledInputsReject()
    {
        var entry = Entry(1, 1, 0);
        Assert.Throws<ArgumentException>(() => new TavernWorldTimedEffects(1, [entry, entry], TavernWorldTimedState.Empty, CancellationToken.None));
        Assert.Throws<ArgumentException>(() => new TavernWorldTimedEffects(1, [entry with { Fingerprint = "short" }], TavernWorldTimedState.Empty, CancellationToken.None));
        var effect = new TavernWorldTimedEffect(entry.Key, entry.Fingerprint, 1, 2);
        Assert.Throws<ArgumentException>(() => TavernWorldTimedEffects.Validate(new([effect, effect], []), CancellationToken.None));
        Assert.Throws<ArgumentException>(() => TavernWorldTimedEffects.Validate(new([effect with { End = 1 }], []), CancellationToken.None));
        var attempt = new TavernWorldTimedEffects(1, [entry], TavernWorldTimedState.Empty, CancellationToken.None);
        Assert.Throws<ArgumentException>(() => attempt.Complete([Key("b1.0")]));
        Assert.Throws<ArgumentException>(() => attempt.Complete([entry.Key, entry.Key]));
        using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
        Assert.Throws<OperationCanceledException>(() => new TavernWorldTimedEffects(1, [entry], TavernWorldTimedState.Empty, cancelled.Token));
    }

    private static TavernWorldTimedEntry Entry(int sticky, int cooldown, int delay) => new(Key("b0.0"), new string('a', 64), sticky, cooldown, delay);
    private static TavernWorldEntryKey Key(string text)
    {
        var parts = text.Split('.'); var number = int.Parse(parts[0].AsSpan(1), CultureInfo.InvariantCulture) + 1;
        return new(Guid.Parse("00000000-0000-0000-0000-" + number.ToString("D12", CultureInfo.InvariantCulture)), int.Parse(parts[1], CultureInfo.InvariantCulture));
    }
    private static TavernWorldTimedState Read(JsonElement state)
    {
        TavernWorldTimedEffect[] Effects(string type) => state.GetProperty(type).EnumerateObject().Select(item => new TavernWorldTimedEffect(
            Key(item.Name), item.Value.GetProperty("hash").GetString()!, item.Value.GetProperty("start").GetInt32(),
            item.Value.GetProperty("end").GetInt32(), item.Value.GetProperty("protected").GetBoolean())).ToArray();
        return new(Effects("sticky"), Effects("cooldown"));
    }
}
