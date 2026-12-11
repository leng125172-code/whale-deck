using System.Globalization;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using WhaleDeck.Application.Services;
using WhaleDeck.Infrastructure;

namespace WhaleDeck.IntegrationTests;

// Uses the real bounded time runtime; exclude unrelated collection JIT/allocation work.
[Collection("Tavern regex settings resource budget")]
public sealed class TavernNativeDateTests
{
    [Fact]
    public void NativeFallbackMatchesPinnedV8AtMillisecondPrecision()
    {
        using var fixture = Fixture("TavernNativeDate");
        Assert.Equal("v26.13.0", fixture.RootElement.GetProperty("node").GetString());
        Assert.Equal("14.6.202.34-node.40", fixture.RootElement.GetProperty("v8").GetString());
        var count = 0;
        foreach (var group in fixture.RootElement.GetProperty("groups").EnumerateArray())
        {
            var id = group.GetProperty("timeZoneId").GetString()!;
            var zone = TimeZoneInfo.FindSystemTimeZoneById(id);
            foreach (var row in group.GetProperty("cases").EnumerateArray())
            {
                var input = row.GetProperty("input").GetString()!;
                var valid = TavernDateParser.TryParse(input, zone, CancellationToken.None, out var milliseconds);
                var expected = row.GetProperty("milliseconds");
                Assert.True(valid == (expected.ValueKind != JsonValueKind.Null), $"{id}/{JsonSerializer.Serialize(input)} validity");
                if (valid) Assert.True(expected.GetInt64() == milliseconds, $"{id}/{JsonSerializer.Serialize(input)}: {milliseconds}");
                count++;
            }
        }
        Assert.Equal(6150, count);
    }

    [Fact]
    public void FixedUpstreamMacroFunctionsUseTheSameFallback()
    {
        using var fixture = Fixture("TavernNativeDateMacros");
        var count = 0;
        foreach (var group in fixture.RootElement.GetProperty("groups").EnumerateArray())
        {
            var id = group.GetProperty("timeZoneId").GetString()!;
            using var formatter = new TavernTimeFormatterFactory().Create(new(
                DateTimeOffset.Parse(group.GetProperty("now").GetString()!, CultureInfo.InvariantCulture), id,
                group.GetProperty("locale").GetString()!), CancellationToken.None);
            foreach (var row in group.GetProperty("cases").EnumerateArray())
            {
                var arguments = row.GetProperty("arguments");
                var actual = formatter.Difference(arguments[0].GetString()!, arguments[1].GetString()!);
                Assert.True(row.GetProperty("expected").GetString() == actual,
                    $"{id}/{row.GetProperty("name").GetString()}: {JsonSerializer.Serialize(actual)}");
                count++;
            }
        }
        Assert.Equal(165, count);
    }

    [Fact]
    public void ParserCannotUseTheHostClockAndKeepsCancellationAndByteLimits()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() => TavernDateParser.TryParse("Jan 2", TimeZoneInfo.Utc, cancellation.Token, out _));
        Assert.Equal("TAVERN_TIME_LIMIT", Assert.Throws<ArgumentException>(() =>
            TavernDateParser.TryParse(new string(' ', TavernContext.MaximumBytes + 1), TimeZoneInfo.Utc, CancellationToken.None, out _)).Message);
        Assert.Equal("TAVERN_TIME_LIMIT", Assert.Throws<ArgumentException>(() =>
            TavernDateParser.TryParse(new string('\u3000', TavernContext.MaximumBytes / 3 + 1), TimeZoneInfo.Utc, CancellationToken.None, out _)).Message);
        Assert.False(TavernDateParser.TryParse("12:34", TimeZoneInfo.Utc, CancellationToken.None, out _));
        Assert.True(TavernDateParser.TryParse("Jan 2", TimeZoneInfo.Utc, CancellationToken.None, out var milliseconds));
        Assert.Equal(new DateTimeOffset(2001, 1, 2, 0, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds(), milliseconds);
    }

    [Fact]
    public void PublishedOutputContainsCompleteParserAndTimeZoneLicenses()
    {
        var root = Path.Combine(AppContext.BaseDirectory, "licenses");
        AssertFile("V8DateParser", "LICENSE.txt", "6ab33af8774a0f396ee3aeeb761e3229057682d6f9fa7f572e390c2cb3a6e509");
        AssertFile("NodaTime", "LICENSE.txt", "cfc7749b96f63bd31c3c42b5c471bf756814053e847c10f3eb003417bc523d30");
        AssertFile("NodaTime", "NOTICE.txt", "b20873f8469e39d5d09bfbafa9ceb101d555cf8de61f8c2a31394161d3b4c6dd");
        Assert.Contains("18b32a3b1552e199a01f1a8d9fd64aa756d3b75b", File.ReadAllText(Path.Combine(root, "V8DateParser", "NOTICE.txt")));
        Assert.Contains("3.3.6", File.ReadAllText(Path.Combine(root, "NodaTime", "DEPENDENCY.txt")));

        void AssertFile(string directory, string file, string hash) => Assert.Equal(hash,
            Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(Path.Combine(root, directory, file)))));
    }

    private static JsonDocument Fixture(string name) => JsonDocument.Parse(Assembly.GetExecutingAssembly()
        .GetManifestResourceStream($"WhaleDeck.IntegrationTests.Fixtures.{name}.upstream.json")!);
}
