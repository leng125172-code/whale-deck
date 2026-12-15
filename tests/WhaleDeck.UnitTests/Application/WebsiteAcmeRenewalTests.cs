using WhaleDeck.Application.Sites;

namespace WhaleDeck.UnitTests.Application;

public sealed class WebsiteAcmeRenewalTests
{
    [Theory]
    [InlineData(120, 80)]
    [InlineData(6 * 86400, 4 * 86400)]
    [InlineData(90 * 86400, 60 * 86400)]
    [InlineData(365 * 86400, 335 * 86400)]
    public void UsesTheLastThirdOfValidityUpToThirtyDays(int seconds, int due)
    {
        var start = DateTimeOffset.UnixEpoch;
        Assert.Equal(start.AddSeconds(due), WebsiteAcmeRenewals.RenewalDate(start, start.AddSeconds(seconds)));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void InvalidDatesCannotScheduleAnOrder(int seconds)
    {
        var start = DateTimeOffset.UnixEpoch;
        Assert.Throws<ArgumentOutOfRangeException>(() => WebsiteAcmeRenewals.RenewalDate(start, start.AddSeconds(seconds)));
    }
}
