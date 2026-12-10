using System.Globalization;
using System.Text.Json;

namespace WhaleDeck.Application.Services;

// Pinned legacy pick: cyrb53 over UTF-16, numeric seedrandom 3.0.5, RC4-drop[256].
// This generator is for repeatable text choices, never credentials or authorization.
public static class TavernChoiceMacros
{
    // Already-cached opaque values must remain downloadable even when they
    // cannot be converted by the evaluator (for example a shadowed toString).
    public static long? ExportSeed(Guid origin, string? header, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (header is not null)
        {
            using var document = JsonDocument.Parse(header);
            if (document.RootElement.TryGetProperty("chat_metadata", out var metadata) && metadata.ValueKind == JsonValueKind.Object &&
                metadata.TryGetProperty("chat_id_hash", out var cached) && Truthy(cached)) return null;
        }
        return long.Parse(ResolveSeed(origin, header, token), CultureInfo.InvariantCulture);
    }

    public static string ResolveSeed(Guid origin, string? header, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (header is not null)
        {
            using var document = JsonDocument.Parse(header);
            if (document.RootElement.TryGetProperty("chat_metadata", out var metadata) && metadata.ValueKind == JsonValueKind.Object)
            {
                if (metadata.TryGetProperty("chat_id_hash", out var cached) && Truthy(cached)) return JsString(cached, token);
                if (metadata.TryGetProperty("main_chat", out var main) && main.ValueKind is not JsonValueKind.Null)
                    return (main.ValueKind == JsonValueKind.String ? Hash(main.GetString()!, token) : 0).ToString(CultureInfo.InvariantCulture);
            }
        }
        return Hash(origin.ToString("D"), token).ToString(CultureInfo.InvariantCulture);
    }

    public static bool Truthy(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Null or JsonValueKind.Undefined or JsonValueKind.False => false,
        JsonValueKind.Number => value.GetDouble() != 0,
        JsonValueKind.String => value.GetString()!.Length != 0,
        _ => true
    };

    private static string JsString(JsonElement value, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString()!,
            JsonValueKind.Number => Number(value.GetDouble()),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            JsonValueKind.Null => "null",
            JsonValueKind.Array => string.Join(',', value.EnumerateArray().Select(item => item.ValueKind == JsonValueKind.Null ? "" : JsString(item, token))),
            JsonValueKind.Object when !value.TryGetProperty("toString", out _) => "[object Object]",
            _ => throw new ArgumentException("TAVERN_MACRO_SEED_INVALID")
        };
    }

    // JS uses fixed notation in [1e-6,1e21); .NET's shortest-roundtrip digits
    // need this notation conversion before entering the upstream string hash.
    private static string Number(double value)
    {
        if (value == 0) return "0";
        var raw = value.ToString("R", CultureInfo.InvariantCulture);
        var index = raw.IndexOf('E');
        if (index < 0) return raw;
        var exponent = int.Parse(raw.AsSpan(index + 1), CultureInfo.InvariantCulture);
        if (exponent is < -6 or >= 21) return raw[..index] + "e" + (exponent >= 0 ? "+" : "-") + Math.Abs(exponent).ToString(CultureInfo.InvariantCulture);
        var negative = value < 0;
        var digits = raw[(negative ? 1 : 0)..index].Replace(".", "", StringComparison.Ordinal);
        var point = exponent + 1;
        return (negative ? "-" : "") + (point <= 0 ? "0." + new string('0', -point) + digits :
            point >= digits.Length ? digits + new string('0', point - digits.Length) : digits[..point] + "." + digits[point..]);
    }

    public static long Hash(string text, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        uint first = 0xdeadbeef, second = 0x41c6ce57;
        unchecked
        {
            for (var index = 0; index < text.Length; index++)
            {
                if ((index & 1023) == 0) token.ThrowIfCancellationRequested();
                first = (first ^ text[index]) * 2654435761;
                second = (second ^ text[index]) * 1597334677;
            }
            first = ((first ^ (first >> 16)) * 2246822507) ^ ((second ^ (second >> 13)) * 3266489909);
            second = ((second ^ (second >> 16)) * 2246822507) ^ ((first ^ (first >> 13)) * 3266489909);
        }
        return (long)(second & 2097151) * 4294967296 + first;
    }

    public static int Pick(string chatSeed, long rawContentHash, int offset, int count, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var seed = Hash(string.Create(CultureInfo.InvariantCulture, $"{chatSeed}-{rawContentHash}-{offset}"), token);
        return (int)Math.Floor(FirstNumericRandom(seed) * count);
    }

    // Adapted from David Bau's MIT seedrandom 3.0.5; full notice is distributed
    // under Infrastructure/licenses/seedrandom. Only the numeric first draw is needed.
    private static double FirstNumericRandom(long seed)
    {
        var text = seed.ToString(CultureInfo.InvariantCulture) + '\0';
        Span<int> key = stackalloc int[text.Length];
        for (var index = 0; index < text.Length; index++) key[index] = text[index] & 255;
        Span<int> state = stackalloc int[256];
        for (var index = 0; index < state.Length; index++) state[index] = index;
        var j = 0;
        for (var index = 0; index < state.Length; index++)
        {
            j = (j + key[index % key.Length] + state[index]) & 255;
            (state[index], state[j]) = (state[j], state[index]);
        }
        var i = 0; j = 0;
        for (var dropped = 0; dropped < 256; dropped++) Next(state, ref i, ref j);
        double n = 0, denominator = 281474976710656, extra = 0;
        for (var chunk = 0; chunk < 6; chunk++) n = n * 256 + Next(state, ref i, ref j);
        while (n < 4503599627370496)
        {
            n = (n + extra) * 256; denominator *= 256; extra = Next(state, ref i, ref j);
        }
        while (n >= 9007199254740992) { n /= 2; denominator /= 2; extra = (uint)extra >> 1; }
        return (n + extra) / denominator;
    }

    private static int Next(Span<int> state, ref int i, ref int j)
    {
        i = (i + 1) & 255; j = (j + state[i]) & 255;
        (state[i], state[j]) = (state[j], state[i]);
        return state[(state[i] + state[j]) & 255];
    }
}
