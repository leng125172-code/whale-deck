using WhaleDeck.Application.Sites;

namespace WhaleDeck.UnitTests.Application;

public sealed class WebsiteCertificateExpiryTests
{
    [Theory]
    [InlineData(30, 1, null)]
    [InlineData(30, 0, "Month")]
    [InlineData(7, 1, "Month")]
    [InlineData(7, 0, "Week")]
    [InlineData(1, 1, "Week")]
    [InlineData(1, 0, "Day")]
    [InlineData(0, 1, "Day")]
    [InlineData(0, 0, "Expired")]
    [InlineData(0, -1, "Expired")]
    public void SelectsOnlyTheMostUrgentStageAtTheExactInstant(int days, int ticks, string? expected)
    {
        var now = new DateTimeOffset(2026, 12, 15, 12, 0, 0, TimeSpan.FromHours(8));
        var expires = now.ToUniversalTime().AddDays(days).AddTicks(ticks);
        Assert.Equal(expected, WebsiteCertificateExpiry.Stage(expires, now));
    }
}
