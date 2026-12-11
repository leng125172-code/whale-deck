using System.Globalization;
using WhaleDeck.Application.Services;
using WhaleDeck.Infrastructure;

namespace WhaleDeck.IntegrationTests;

// Uses the real bounded time runtime; exclude unrelated collection JIT/allocation work.
[Collection("Tavern regex settings resource budget")]
public sealed class TavernTimeOperationTests
{
    [Fact]
    public void CaptureReadsClockOnceCreatesOnlyOnUseAndDisposesExactlyOnce()
    {
        var clock = new Clock(); var factory = new Factory();
        var operations = new TavernTimeOperations(clock, factory);
        var captured = clock.Now;
        var operation = operations.Capture(new("US/Eastern", "en-US"), CancellationToken.None);
        Assert.Equal(1, clock.Reads); Assert.Equal(0, factory.Created);
        clock.Now = captured.AddDays(2);
        Assert.Equal(captured.ToString("O", CultureInfo.InvariantCulture), operation.Format("x"));
        Assert.Equal(captured, factory.Environment!.Now); Assert.Equal(1, factory.Created);
        Assert.Equal("US/Eastern", operation.Snapshot.TimeZoneId); Assert.Equal("en", operation.Snapshot.Locale);
        operation.Format("x"); Assert.Equal(1, clock.Reads); Assert.Equal(1, factory.Created);
        operation.Dispose(); operation.Dispose(); Assert.Equal(1, factory.Disposed);
        Assert.Throws<ObjectDisposedException>(() => operation.Format("x"));
    }

    [Fact]
    public void CancelledAndInvalidOperationsCannotCreateAnEngine()
    {
        var clock = new Clock(); var factory = new Factory(); var operations = new TavernTimeOperations(clock, factory);
        using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() => operations.Capture(null, cancellation.Token));
        Assert.Equal(0, clock.Reads);
        Assert.Equal("TAVERN_TIME_INVALID", Assert.Throws<ArgumentException>(() => operations.Capture(new("../private", "en"), CancellationToken.None)).Message);
        using var pending = new CancellationTokenSource();
        using var operation = operations.Capture(null, pending.Token); pending.Cancel();
        Assert.Throws<OperationCanceledException>(() => operation.Format("x"));
        Assert.Equal(0, factory.Created);
    }

    [Fact]
    public void WholeOperationDeadlineRejectsALateSuccessfulFormatterResult()
    {
        var factory = new Factory { Work = () => Thread.Sleep(2100) };
        using var operation = new TavernTimeOperations(new Clock(), factory).Capture(null, CancellationToken.None);
        Assert.Equal("TAVERN_TIME_LIMIT", Assert.Throws<ArgumentException>(() => operation.Format("x")).Message);
    }

    [Theory]
    [InlineData("US/Eastern", "19:00")]
    [InlineData("Asia/Calcutta", "05:30")]
    [InlineData("Etc/UTC", "00:00")]
    public void BrowserIanaAliasesUseTheActualSystemRules(string zone, string expected)
    {
        using var formatter = new TavernTimeFormatterFactory().Create(new(new DateTimeOffset(2024, 1, 2, 0, 0, 0, TimeSpan.Zero), zone), CancellationToken.None);
        Assert.Equal(expected, formatter.Format("HH:mm"));
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UnixEpoch;
        public int Reads { get; private set; }
        public override DateTimeOffset GetUtcNow() { Reads++; return Now; }
    }

    private sealed class Factory : ITavernTimeFormatterFactory
    {
        public int Created { get; private set; }
        public int Disposed { get; private set; }
        public TavernTimeEnvironment? Environment { get; private set; }
        public Action? Work { get; init; }
        public void Validate(TavernTimeEnvironment environment, CancellationToken token) => new TavernTimeFormatterFactory().Validate(environment, token);
        public ITavernTimeFormatter Create(TavernTimeEnvironment environment, CancellationToken token)
        { Created++; Environment = environment; return new Formatter(this, environment); }
        private sealed class Formatter(Factory factory, TavernTimeEnvironment environment) : ITavernTimeFormatter
        {
            public string Locale => "en";
            public string Format(string format) { factory.Work?.Invoke(); return environment.Now.ToString("O", CultureInfo.InvariantCulture); }
            public string FormatUtcOffset(string offset) => throw new NotSupportedException();
            public string Difference(string first, string second) => throw new NotSupportedException();
            public string HumanizeSinceIso(string timestamp) => throw new NotSupportedException();
            public bool? IsStrictIsoValue(string json) => throw new NotSupportedException();
            public string? TryStringifyValue(string json) => throw new NotSupportedException();
            public string UnixMillisecondsIso(double milliseconds) => throw new NotSupportedException();
            public string CurrentMonthForName(string name) => throw new NotSupportedException();
            public string? HumanizeSinceValue(string json) => throw new NotSupportedException();
            public void Dispose() => factory.Disposed++;
        }
    }
}
