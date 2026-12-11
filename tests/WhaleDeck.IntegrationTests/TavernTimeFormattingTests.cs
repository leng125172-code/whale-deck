using System.Globalization;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using WhaleDeck.Application.Services;
using WhaleDeck.Infrastructure;

namespace WhaleDeck.IntegrationTests;

// Uses the real bounded time runtime; exclude unrelated collection JIT/allocation work.
[Collection("Tavern regex settings resource budget")]
public sealed class TavernTimeFormattingTests
{
    [Fact]
    public void RuntimeCarriesExactPinnedLibraryAndCompleteLicense()
    {
        using var library = typeof(TavernTimeFormatterFactory).Assembly.GetManifestResourceStream("WhaleDeck.Moment.2.30.1.js")!;
        Assert.Equal("69ad644b0ab4b3c39486a909655430e53a3436ef05b207b127e74da669d97325", Convert.ToHexStringLower(SHA256.HashData(library)));
        var directory = Path.Combine(AppContext.BaseDirectory, "licenses", "Moment");
        Assert.Equal("8f38f320bbf5eb84c08e08676f7ee1d2204ebe5797f6a090d077329cf212fca3", Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(Path.Combine(directory, "LICENSE.txt")))));
        var notice = File.ReadAllText(Path.Combine(directory, "NOTICE.txt"));
        Assert.Contains("Moment 2.30.1", notice);
        Assert.Contains("7e8663cd9c184a550b37238218bdd32c6efc68e9", notice);
        Assert.Contains("Integrity: sha512-", notice);
    }

    [Fact]
    public void FixedMomentRuntimeMatchesActualPinnedMacrosAcrossClocksLocalesAndDst()
    {
        using var stream = Assembly.GetExecutingAssembly()
            .GetManifestResourceStream("WhaleDeck.IntegrationTests.Fixtures.TavernTimeFormatting.upstream.json")!;
        using var fixture = JsonDocument.Parse(stream);
        var count = 0;
        foreach (var group in fixture.RootElement.GetProperty("groups").EnumerateArray())
        {
            var environment = new TavernTimeEnvironment(DateTimeOffset.Parse(group.GetProperty("now").GetString()!, CultureInfo.InvariantCulture),
                group.GetProperty("timeZoneId").GetString()!, group.GetProperty("locale").GetString()!);
            using var formatter = new TavernTimeFormatterFactory().Create(environment, CancellationToken.None);
            Assert.Equal(group.GetProperty("effectiveLocale").GetString(), formatter.Locale);
            foreach (var row in group.GetProperty("cases").EnumerateArray())
            {
                var arguments = row.GetProperty("arguments").EnumerateArray().Select(value => value.GetString()!).ToArray();
                var actual = row.GetProperty("operation").GetString() switch
                {
                    "format" => formatter.Format(arguments[0]),
                    "offset" => formatter.FormatUtcOffset(arguments[0]),
                    "difference" => formatter.Difference(arguments[0], arguments[1]),
                    "since" => formatter.HumanizeSinceIso(arguments[0]),
                    _ => throw new InvalidOperationException("Unknown fixed fixture operation")
                };
                Assert.True(row.GetProperty("expected").GetString() == actual,
                    $"{environment.TimeZoneId}/{environment.Locale}/{environment.Now:O}/{row.GetProperty("name").GetString()}: {JsonSerializer.Serialize(actual)}");
                count++;
            }
        }
        Assert.Equal(1148, count);
    }

    [Fact]
    public void SeparateEnginesKeepCapturedClocksLocalesAndZonesIndependent()
    {
        var factory = new TavernTimeFormatterFactory();
        var now = new DateTimeOffset(2001, 2, 3, 4, 5, 6, TimeSpan.Zero);
        using var first = factory.Create(new(now, "UTC", "en"), CancellationToken.None);
        var original = first.Format("YYYY-MM-DD HH:mm:ss Z LL");
        using (var second = factory.Create(new(now.AddYears(2), "Asia/Shanghai", "zh-cn"), CancellationToken.None))
        {
            Assert.StartsWith("2003-02-03 12:05:06 +08:00", second.Format("YYYY-MM-DD HH:mm:ss Z LL"));
            Assert.Equal("zh-cn", second.Locale);
            Assert.Equal(original, first.Format("YYYY-MM-DD HH:mm:ss Z LL"));
        }
        Assert.StartsWith("2001-02-03 04:05:06 +00:00", original);
        Assert.Equal(original, first.Format("YYYY-MM-DD HH:mm:ss Z LL"));
        Assert.Equal("globalThis.process.exit(1)", first.Format("[globalThis.process.exit(1)]"));
    }

    [Theory]
    [InlineData("../etc/passwd", "en")]
    [InlineData("/etc/localtime", "en")]
    [InlineData("Unregistered/Zone", "en")]
    [InlineData("UTC", "en<script>")]
    [InlineData("UTC", "")]
    public void InvalidEnvironmentCannotReachFormatting(string zone, string locale)
    {
        Assert.Equal("TAVERN_TIME_INVALID", Assert.Throws<ArgumentException>(() =>
            new TavernTimeFormatterFactory().Create(new(DateTimeOffset.UtcNow, zone, locale), CancellationToken.None)).Message);
    }

    [Fact]
    public void ConcurrentEnginesKeepSeparateCapturedClocksLocalesAndTimeZones()
    {
        Parallel.For(0, 4, new ParallelOptions { MaxDegreeOfParallelism = 4 }, index =>
        {
            var now = new DateTimeOffset(2024, 1, 2, 3, 4, 5, TimeSpan.Zero).AddDays(index);
            var east = index % 2 == 1;
            using var formatter = new TavernTimeFormatterFactory().Create(new(now, east ? "Asia/Shanghai" : "UTC", east ? "de" : "en"), CancellationToken.None);
            var expected = now.AddHours(east ? 8 : 0).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
            for (var pass = 0; pass < 8; pass++) Assert.Equal(expected, formatter.Format("YYYY-MM-DD HH:mm:ss"));
            Assert.Equal(east ? "de" : "en", formatter.Locale);
        });
    }

    [Fact]
    public void CancellationAndInputLimitsRemainBounded()
    {
        var factory = new TavernTimeFormatterFactory();
        var environment = new TavernTimeEnvironment(DateTimeOffset.UtcNow, "UTC");
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Assert.Throws<OperationCanceledException>(() => factory.Create(environment, cancelled.Token));
        using var ongoing = new CancellationTokenSource();
        using var formatter = factory.Create(environment, ongoing.Token);
        Assert.Equal("TAVERN_TIME_INVALID", Assert.Throws<ArgumentException>(() => formatter.FormatUtcOffset("+١")).Message);
        Assert.Equal("TAVERN_TIME_LIMIT", Assert.Throws<ArgumentException>(() => formatter.Format(new string('x', TavernContext.MaximumBytes + 1))).Message);
        ongoing.Cancel();
        Assert.Throws<OperationCanceledException>(() => formatter.Format("LT"));
    }
}
