using NodaTime;

namespace WhaleDeck.Infrastructure;

// A pinned TZDB supplies historical second precision and whole-day changes.
// Gregorian future rules repeat every 400 years beyond the library's range.
internal static class TavernDateZone
{
    private static readonly long Minimum = Instant.MinValue.ToUnixTimeMilliseconds();
    private static readonly long Maximum = Instant.MaxValue.ToUnixTimeMilliseconds();
    private static readonly long FutureCycle = Instant.FromUtc(9600, 1, 1, 0, 0).ToUnixTimeMilliseconds();
    private const long CycleMilliseconds = 146097L * 86400000;

    public static DateTimeZone Get(string id) => DateTimeZoneProviders.Tzdb.GetZoneOrNull(id)
        ?? throw new ArgumentException("TAVERN_TIME_INVALID");

    public static TimeSpan GetUtcOffset(long milliseconds, string id)
    {
        var zone = Get(id);
        var bounded = Bound(milliseconds);
        return zone.GetUtcOffset(Instant.FromUnixTimeMilliseconds(bounded)).ToTimeSpan();
    }

    public static double ToUtc(double wall, string id)
    {
        var zone = Get(id);
        var bounded = Bound((long)wall);
        if (wall < Minimum) return wall - zone.GetUtcOffset(Instant.MinValue).Milliseconds;
        var local = Instant.FromUnixTimeMilliseconds(bounded).InUtc().LocalDateTime;
        // For folds choose the first occurrence; for gaps use the offset before
        // the jump. This also handles the 24-hour Apia date-line transition.
        return wall - zone.MapLocal(local).EarlyInterval.WallOffset.Milliseconds;
    }

    private static long Bound(long milliseconds) => milliseconds < Minimum ? Minimum : milliseconds > Maximum
        ? FutureCycle + (milliseconds - FutureCycle) % CycleMilliseconds : milliseconds;
}
