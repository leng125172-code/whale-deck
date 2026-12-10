using System.Diagnostics;

namespace WhaleDeck.Application.Services;

// The orchestration layer captures Now once for an operation. A formatter must
// not read a browser-supplied clock or carry mutable state to another operation.
public sealed record TavernTimeEnvironment(DateTimeOffset Now, string TimeZoneId, string Locale = "en");
public sealed record TavernTimeRequest(string? TimeZoneId = null, string? Locale = null);

public interface ITavernTimeFormatter : IDisposable
{
    string Locale { get; }
    string Format(string format);
    string FormatUtcOffset(string offset);
    string Difference(string first, string second);
    string HumanizeSinceIso(string timestamp);
    bool? IsStrictIsoValue(string json);
    string? TryStringifyValue(string json);
    string UnixMillisecondsIso(double milliseconds);
    string CurrentMonthForName(string name);
    string? HumanizeSinceValue(string json);
}

public interface ITavernTimeFormatterFactory
{
    void Validate(TavernTimeEnvironment environment, CancellationToken token);
    ITavernTimeFormatter Create(TavernTimeEnvironment environment, CancellationToken token);
}

public sealed class TavernTimeOperations(TimeProvider clock, ITavernTimeFormatterFactory formatters)
{
    public TimeProvider Clock => clock;

    public TavernTimeOperation Capture(TavernTimeRequest? request, CancellationToken token)
    {
        var options = Normalize(request, token);
        return new(formatters, new(clock.GetUtcNow(), options.TimeZoneId!, options.Locale!), token);
    }

    public TavernTimeRequest Normalize(TavernTimeRequest? request, CancellationToken token)
    {
        var options = new TavernTimeRequest(request?.TimeZoneId ?? "UTC", request?.Locale ?? "en");
        formatters.Validate(new(DateTimeOffset.UnixEpoch, options.TimeZoneId!, options.Locale!), token);
        return options;
    }
}

// One operation owns its engine. Validation/capture do not instantiate Moment;
// only a time macro does. No caller-supplied clock is accepted by Capture.
public sealed class TavernTimeOperation : ITavernTimeFormatter
{
    private readonly ITavernTimeFormatterFactory factory;
    private readonly TavernTimeEnvironment environment;
    private readonly CancellationToken token;
    private readonly Stopwatch started = Stopwatch.StartNew();
    internal TavernTimeOperation(ITavernTimeFormatterFactory factory, TavernTimeEnvironment environment, CancellationToken token)
    { this.factory = factory; this.environment = environment; this.token = token; }
    private ITavernTimeFormatter? formatter;
    private bool disposed;
    private ITavernTimeFormatter Formatter
    {
        get { Check(); return formatter ??= factory.Create(environment, token); }
    }
    public TavernTimeEnvironment Environment => environment;
    public TavernTimeEnvironment Snapshot => environment with { Locale = Locale };
    public string Locale => Invoke(value => value.Locale);
    public string Format(string format) => Invoke(value => value.Format(format));
    public string FormatUtcOffset(string offset) => Invoke(value => value.FormatUtcOffset(offset));
    public string Difference(string first, string second) => Invoke(value => value.Difference(first, second));
    public string HumanizeSinceIso(string timestamp) => Invoke(value => value.HumanizeSinceIso(timestamp));
    public bool? IsStrictIsoValue(string json) => Invoke(value => value.IsStrictIsoValue(json));
    public string? TryStringifyValue(string json) => Invoke(value => value.TryStringifyValue(json));
    public string UnixMillisecondsIso(double milliseconds) => Invoke(value => value.UnixMillisecondsIso(milliseconds));
    public string CurrentMonthForName(string name) => Invoke(value => value.CurrentMonthForName(name));
    public string? HumanizeSinceValue(string json) => Invoke(value => value.HumanizeSinceValue(json));
    private T Invoke<T>(Func<ITavernTimeFormatter, T> action)
    { var result = action(Formatter); Check(); return result; }
    private void Check()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        token.ThrowIfCancellationRequested();
        if (started.Elapsed >= TimeSpan.FromSeconds(2)) throw new ArgumentException("TAVERN_TIME_LIMIT");
    }
    public void Dispose() { if (disposed) return; disposed = true; formatter?.Dispose(); }
}
