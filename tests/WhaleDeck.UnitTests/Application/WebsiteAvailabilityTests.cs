using WhaleDeck.Application.Sites;

namespace WhaleDeck.UnitTests.Application;

public sealed class WebsiteAvailabilityTests
{
    [Theory]
    [InlineData("Timeout", null)]
    [InlineData("ConnectionFailed", null)]
    [InlineData("TlsFailed", null)]
    [InlineData("GenerationMismatch", null)]
    [InlineData("Response", 301)]
    [InlineData("Response", 403)]
    [InlineData("Response", 503)]
    public void RequiresTwoFailuresAndOnlyNotifiesOnceUntilRecovery(string result, int? status)
    {
        var first = WebsiteAvailabilityTransition.Next("Pending", 0, null, result, status);
        Assert.Equal(new("Pending", 1, null), first);
        var second = WebsiteAvailabilityTransition.Next(first.State, first.Failures, result, result, status);
        Assert.Equal(new("Down", 2, "WEBSITE_CHECK_DOWN"), second);
        Assert.Equal(new("Down", 2, null), WebsiteAvailabilityTransition.Next("Down", 2, result, result, status));
        Assert.Equal(new("Up", 0, "WEBSITE_CHECK_RECOVERED"), WebsiteAvailabilityTransition.Next("Down", 2, result, "Response", 204));
        Assert.Equal(new("Up", 0, null), WebsiteAvailabilityTransition.Next("Up", 0, "Response", "Response", 200));
    }

    [Fact]
    public void AFailedCheckAndAnHttpErrorAreNotTwoFailedRequests()
    {
        Assert.Equal(new("Up", 1, null), WebsiteAvailabilityTransition.Next("Up", 1, "Timeout", "CheckFailed", null));
        Assert.Equal(new("Up", 1, null), WebsiteAvailabilityTransition.Next("Up", 1, "CheckFailed", "Response", 503));
        Assert.Equal(new("Indeterminate", 2, "WEBSITE_CHECK_UNAVAILABLE"),
            WebsiteAvailabilityTransition.Next("Up", 1, "CheckFailed", "CheckFailed", null));
        Assert.Equal(new("Indeterminate", 2, null), WebsiteAvailabilityTransition.Next("Indeterminate", 2, "CheckFailed", "CheckFailed", null));
        Assert.Equal(new("Up", 0, "WEBSITE_CHECK_RECOVERED"), WebsiteAvailabilityTransition.Next("Indeterminate", 2, "CheckFailed", "Response", 200));
        Assert.Equal(new("Up", 0, null), WebsiteAvailabilityTransition.Next("Up", 1, "Timeout", "Response", 200));
        Assert.Equal(new("Paused", 0, "WEBSITE_CHECK_PAUSED"), WebsiteAvailabilityTransition.Next("Down", 2, "Response", "Paused", null));
    }
}
