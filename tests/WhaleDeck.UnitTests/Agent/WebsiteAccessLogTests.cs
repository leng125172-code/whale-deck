using WhaleDeck.Agent.Sites;

namespace WhaleDeck.UnitTests.Agent;

public sealed class WebsiteAccessLogTests
{
    private static readonly Guid Site = Guid.Parse("11111111-1111-4111-8111-111111111111");
    private const string Stamp = "2026-12-15T08:01:02.123456789Z ";
    private static string Entry(string id) => Stamp + "{\"site\":\"" + id + "\",\"status\":404,\"bytes\":172,\"seconds\":1.023}\n";

    [Fact]
    public void OnlyReturnsMatchingGeneratedRecords()
    {
        var valid = Entry(Site.ToString("N"));
        var input = Entry("unmatched") + Entry(Guid.NewGuid().ToString("N")) + valid +
            valid.Replace("404", "700", StringComparison.Ordinal) +
            valid.Replace("172", "-20", StringComparison.Ordinal) +
            valid.Replace("1.023", "1e9", StringComparison.Ordinal) +
            valid.Replace("2026-12", "2026-13", StringComparison.Ordinal) +
            valid.Replace("}", ",\"url\":\"private\"}", StringComparison.Ordinal) +
            valid.Replace(Stamp, "", StringComparison.Ordinal);
        var row = Assert.Single(WebsiteAccessLog.Parse(Site, input));
        Assert.Equal(404, row.Status);
        Assert.Equal(172, row.BodyBytes);
        Assert.Equal(1023, row.DurationMs);
        Assert.Equal(new DateTimeOffset(2026, 12, 15, 8, 1, 2, TimeSpan.Zero).AddTicks(1234567), row.AtUtc);
    }

    [Fact]
    public void RejectsPartialOrOversizedSamplesRatherThanReportingWrongTotals()
    {
        var line = Entry(Site.ToString("N"));
        Assert.Empty(WebsiteAccessLog.Parse(Site, ""));
        Assert.Throws<InvalidOperationException>(() => WebsiteAccessLog.Parse(Site, line.TrimEnd()));
        Assert.Throws<InvalidOperationException>(() => WebsiteAccessLog.Parse(Site, new string('x', 65535) + "\n"));
        Assert.Equal(256, WebsiteAccessLog.Parse(Site, string.Concat(Enumerable.Repeat(line, 256))).Count);
        Assert.Throws<InvalidOperationException>(() => WebsiteAccessLog.Parse(Site, string.Concat(Enumerable.Repeat(line, 257))));
    }
}
