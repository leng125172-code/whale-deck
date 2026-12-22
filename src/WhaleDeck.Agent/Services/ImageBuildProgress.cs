using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace WhaleDeck.Agent.Services;

internal static partial class ImageBuildProgress
{
    // A BuildKit vertex can include the entire command, credentials and paths. Only
    // copy the instruction and step numbers, never the stage name or command text.
    [GeneratedRegex(@"\A\[(?:[a-zA-Z0-9_.-]+ )?([1-9][0-9]{0,4})/([1-9][0-9]{0,4})\] (COPY|RUN|FROM|WORKDIR|USER|ENV|LABEL|EXPOSE|CMD|ENTRYPOINT)(?: |$)", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex Step();

    internal static async Task<string?> ReadAsync(Stream stream, Action<string> report, CancellationToken token)
    {
        var buffer = new byte[8192];
        const int limit = 65536;
        var line = new byte[limit];
        var length = 0;
        string? failed = null;
        Exception? writeError = null;
        int count;
        while ((count = await stream.ReadAsync(buffer, token)) > 0)
        {
            for (var i = 0; i < count; i++)
            {
                if (buffer[i] != '\n')
                {
                    if (length < line.Length) line[length++] = buffer[i];
                    else length = line.Length + 1;
                    continue;
                }
                if (length is > 0 and <= limit) Parse(line.AsMemory(0, length));
                length = 0;
            }
        }
        if (length is > 0 and <= limit) Parse(line.AsMemory(0, length));
        if (writeError is not null) throw new IOException("Cannot record build progress.", writeError);
        return failed;

        void Parse(ReadOnlyMemory<byte> data)
        {
            if (writeError is not null || !System.Text.Unicode.Utf8.IsValid(data.Span)) return;
            try
            {
                using var json = JsonDocument.Parse(data);
                if (json.RootElement.ValueKind != JsonValueKind.Object ||
                    !json.RootElement.TryGetProperty("vertexes", out var vertices) ||
                    vertices.ValueKind != JsonValueKind.Array) return;
                foreach (var vertex in vertices.EnumerateArray())
                {
                    if (vertex.ValueKind != JsonValueKind.Object ||
                        !vertex.TryGetProperty("started", out var started) || started.ValueKind != JsonValueKind.String ||
                        !vertex.TryGetProperty("name", out var name) || name.ValueKind != JsonValueKind.String) continue;
                    var step = Step().Match(name.GetString()!);
                    if (!step.Success || int.Parse(step.Groups[1].Value, CultureInfo.InvariantCulture) >
                        int.Parse(step.Groups[2].Value, CultureInfo.InvariantCulture)) continue;
                    var phase = $"BuildStep:{step.Groups[3].Value}:{step.Groups[1].Value}/{step.Groups[2].Value}";
                    if (vertex.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.String &&
                        !string.IsNullOrWhiteSpace(error.GetString())) failed ??= phase;
                    else if (!vertex.TryGetProperty("completed", out _) && failed is null)
                    {
                        // Drain stderr even when persistence fails, or Buildx can block on a full pipe.
                        try { report(phase); }
                        catch (Exception errorWriting) { writeError = errorWriting; return; }
                    }
                }
            }
            catch (Exception e) when (e is JsonException or InvalidOperationException) { } // Buildx can also print non-JSON diagnostics.
        }
    }
}
