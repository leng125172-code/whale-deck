using WhaleDeck.Agent.Sites;

namespace WhaleDeck.UnitTests.Agent;

[System.Runtime.Versioning.SupportedOSPlatform("linux")]
public sealed class SiteRuntimeReplayTests
{
    [Fact]
    public async Task ColdFirstStartRechecksIntentBeforeRetryAndBeforeReceipt()
    {
        if (!OperatingSystem.IsLinux()) return;
        var calls = new List<string>();
        var deadlines = new List<CancellationToken>();
        await SiteRuntimeProvisioning.VerifyInitialRuntimeAsync(token =>
        {
            calls.Add("verify");
            deadlines.Add(token);
            if (deadlines.Count == 1) throw new TaskCanceledException();
            return Task.CompletedTask;
        }, _ => { calls.Add("guard"); return Task.CompletedTask; }, default);
        Assert.Equal(["verify", "guard", "verify", "guard"], calls);
        Assert.NotEqual(deadlines[0], deadlines[1]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ChangedIntentBlocksRetryOrReceipt(bool timeout)
    {
        if (!OperatingSystem.IsLinux()) return;
        var checks = 0;
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            SiteRuntimeProvisioning.VerifyInitialRuntimeAsync(_ =>
            {
                checks++;
                if (timeout) throw new OperationCanceledException();
                return Task.CompletedTask;
            }, _ => throw new InvalidOperationException("SITE_RUNTIME_REPLAY_MISMATCH"), default));
        Assert.Equal(1, checks);
    }

    [Fact]
    public async Task SecondInitialProbeTimeoutLeavesCreationUnresolved()
    {
        if (!OperatingSystem.IsLinux()) return;
        var checks = 0;
        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            SiteRuntimeProvisioning.VerifyInitialRuntimeAsync(_ =>
            {
                checks++;
                throw new OperationCanceledException();
            }, _ => Task.CompletedTask, default));
        Assert.Equal(2, checks);
    }

    [Fact]
    public async Task InspectionTimeoutRevalidatesBeforeFreshInspection()
    {
        if (!OperatingSystem.IsLinux()) return;
        var calls = new List<string>();
        await SiteRuntimeProvisioning.VerifyRecordedRuntimeAsync(_ =>
        {
            calls.Add("inspect");
            if (calls.Count == 1) throw new TaskCanceledException();
            return Task.CompletedTask;
        }, _ => { calls.Add("revalidate"); return Task.CompletedTask; }, default);
        Assert.Equal(["inspect", "revalidate", "inspect"], calls);
    }

    [Fact]
    public async Task DoesNotConcealASecondTimeout()
    {
        if (!OperatingSystem.IsLinux()) return;
        var calls = 0;
        await Assert.ThrowsAsync<OperationCanceledException>(() => SiteRuntimeProvisioning.VerifyRecordedRuntimeAsync(
            _ => { calls++; throw new OperationCanceledException(); }, _ => Task.CompletedTask, default));
        Assert.Equal(2, calls);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ChangedReceiptOrAuthorizationRefusesAnotherRead(bool revoked)
    {
        if (!OperatingSystem.IsLinux()) return;
        var calls = 0;
        Exception failure = revoked ? new UnauthorizedAccessException() : new InvalidOperationException();
        var actual = await Record.ExceptionAsync(() => SiteRuntimeProvisioning.VerifyRecordedRuntimeAsync(
            _ => { calls++; throw new OperationCanceledException(); }, _ => throw failure, default));
        Assert.Same(failure, actual);
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task ExplicitIdentityMismatchIsNeverRetried()
    {
        if (!OperatingSystem.IsLinux()) return;
        var calls = 0;
        await Assert.ThrowsAsync<InvalidOperationException>(() => SiteRuntimeProvisioning.VerifyRecordedRuntimeAsync(
            _ => { calls++; throw new InvalidOperationException(); }, _ => throw new IOException(), default));
        Assert.Equal(1, calls);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task StopDuringInspectionOrRevalidationPreventsAnotherInspection(bool duringInspection)
    {
        if (!OperatingSystem.IsLinux()) return;
        using var stop = new CancellationTokenSource();
        var calls = 0;
        var revalidated = false;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => SiteRuntimeProvisioning.VerifyRecordedRuntimeAsync(
            _ =>
            {
                calls++;
                if (duringInspection) stop.Cancel();
                throw new OperationCanceledException();
            }, _ =>
            {
                revalidated = true;
                stop.Cancel();
                return Task.CompletedTask;
            }, stop.Token));
        Assert.Equal(1, calls);
        Assert.Equal(!duringInspection, revalidated);
    }
}
