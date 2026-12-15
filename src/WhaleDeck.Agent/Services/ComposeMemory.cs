using System.Globalization;

namespace WhaleDeck.Agent.Services;

/// <summary>Compose preserves units in --no-interpolate output but emits bytes after resolution.</summary>
internal static class ComposeMemory
{
    internal const long MiB = 1024 * 1024;

    internal static long? Bytes(string? literal)
    {
        if (literal is null) return 0;
        var value = literal.AsSpan().Trim();
        if (value.Length is 0 or > 64) return null;
        var end = 0;
        while (end < value.Length && (char.IsAsciiDigit(value[end]) || value[end] == '.')) end++;
        if (!decimal.TryParse(value[..end], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var count))
            return null;
        var multiplier = value[end..].TrimStart().ToString().ToLowerInvariant() switch
        {
            "" or "b" => 1L,
            "k" or "kb" or "kib" => 1024L,
            "m" or "mb" or "mib" => MiB,
            "g" or "gb" or "gib" => 1024L * MiB,
            "t" or "tb" or "tib" => MiB * MiB,
            "p" or "pb" or "pib" => 1024L * MiB * MiB,
            _ => 0L
        };
        if (multiplier == 0 || count > (decimal)long.MaxValue / multiplier) return null;
        return (long)(count * multiplier);
    }
}
