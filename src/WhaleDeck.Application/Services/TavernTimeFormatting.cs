namespace WhaleDeck.Application.Services;

// The orchestration layer captures Now once for an operation. A formatter must
// not read a browser-supplied clock or carry mutable state to another operation.
public sealed record TavernTimeEnvironment(DateTimeOffset Now, string TimeZoneId, string Locale = "en");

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
    ITavernTimeFormatter Create(TavernTimeEnvironment environment, CancellationToken token);
}
