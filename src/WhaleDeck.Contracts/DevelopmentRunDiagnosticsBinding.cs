using System.Text;
using System.Text.RegularExpressions;
using WhaleDeck.Contracts.Agent.V1;

namespace WhaleDeck.Contracts;

public static partial class DevelopmentRunDiagnosticsBinding
{
    public const int MaximumReceiptBytes = 32768;
    private const ulong MaximumExactNumber = 9_007_199_254_740_991;
    private const uint ScanLimitBytes = 1024 * 1024;
    private const uint MaximumResourceSamples = 20_000;
    private const int MaximumTimelinePoints = 64;
    private const uint MaximumTimelineElapsedMs = 3_610_000;
    private const int MaximumErrorCodes = 32;
    private const int MaximumLocations = 8;
    private const int MaximumPathBytes = 192;
    private static readonly string[] SourceSuffixes = [".cs", ".fs", ".vb", ".razor", ".cshtml", ".csproj", ".fsproj", ".vbproj"];
    private static readonly string[] NodeSourceSuffixes = [".js", ".cjs", ".mjs", ".ts", ".cts", ".mts"];
    private static readonly string[] PythonSourceSuffixes = [".py", ".pyw"];

    private static readonly HashSet<string> Categories =
        ["NoSpace", "QuotaExceeded", "OutOfMemory", "RuntimeStartupFailure", "PermissionDenied", "ResourceUnavailable"];

    private static readonly HashSet<string> ResourceFields =
        ["memory.events:oom", "memory.events:oom_kill", "memory.events:max", "pids.events:max",
            "cpu.stat:usage_usec", "cpu.stat:nr_throttled", "cpu.stat:throttled_usec", "memory.peak:bytes"];

    public static bool IsValid(WorkspaceRunDiagnostics value, bool captureLocations = false, bool captureStackFrames = false,
        bool nodeStackFrames = false, bool pythonStackFrames = false, bool captureResourceTimeline = false) =>
        value.OutputBytes <= MaximumExactNumber && value.ScanLimitBytes == ScanLimitBytes &&
        value.ScannedBytes == Math.Min(value.OutputBytes, ScanLimitBytes) &&
        value.ScanLimited == (value.OutputBytes > value.ScannedBytes) &&
        value.UntrustedErrorCodes.Count <= MaximumErrorCodes &&
        (!value.ErrorCodesLimited || value.UntrustedErrorCodes.Count == MaximumErrorCodes) &&
        (value.ScannedBytes > 0 || value.UntrustedErrorCodes.Count + value.UntrustedCategories.Count == 0) &&
        SortedUnique(value.UntrustedErrorCodes, code => ErrorCode().IsMatch(code)) &&
        SortedUnique(value.UntrustedCategories, Categories.Contains) &&
        value.ResourceSamples <= MaximumResourceSamples &&
        (value.ResourceSamples == 0) == (value.ResourceMaxima.Count == 0) &&
        value.ResourceMaxima.All(item => ResourceFields.Contains(item.Key) && item.Value <= MaximumExactNumber) &&
        (captureLocations ? value.Locations is { } locations && ValidLocations(locations) : value.Locations is null) &&
        (captureStackFrames ? value.StackFrames is { } frames && ValidStackFrames(frames, value.ScannedBytes, nodeStackFrames, pythonStackFrames)
            : value.StackFrames is null) &&
        (captureResourceTimeline ? value.ResourceTimeline is { } timeline && ValidTimeline(timeline, value.ResourceSamples,
            value.ResourceMaxima.TryGetValue("cpu.stat:usage_usec", out var cpu) ? cpu : null)
            : value.ResourceTimeline is null);

    internal static bool ValidTimeline(WorkspaceRunResourceTimeline timeline, uint samples = MaximumTimelinePoints,
        ulong? maximumCpu = MaximumExactNumber)
    {
        if (timeline.Points.Count == 0) return !timeline.Limited;
        if (timeline.Points.Count > MaximumTimelinePoints || timeline.Points.Count > samples || maximumCpu is null)
            return false;
        WorkspaceRunResourcePoint? previous = null;
        foreach (var point in timeline.Points)
        {
            if (point.ElapsedMs > MaximumTimelineElapsedMs || point.CpuUsageUsec > maximumCpu || point.MemoryCurrentBytes > MaximumExactNumber ||
                previous is not null && (point.ElapsedMs <= previous.ElapsedMs || point.CpuUsageUsec < previous.CpuUsageUsec))
                return false;
            previous = point;
        }
        return true;
    }

    private static bool ValidStackFrames(WorkspaceRunStackFrames frames, uint scannedBytes, bool nodeStackFrames, bool pythonStackFrames)
    {
        if (frames.Items.Count > MaximumLocations || scannedBytes == 0 && (frames.Items.Count != 0 || frames.Limited))
            return false;
        var seen = new HashSet<(string File, uint Line, uint Column)>();
        var suffixes = pythonStackFrames ? PythonSourceSuffixes : nodeStackFrames ? NodeSourceSuffixes : SourceSuffixes;
        return frames.Items.All(frame => frame.Line is >= 1 and <= 1_000_000 &&
            (nodeStackFrames ? frame.HasColumn && frame.Column is >= 1 and <= 1_000_000 : !frame.HasColumn) &&
            ValidPath(frame.File, suffixes) && seen.Add((frame.File, frame.Line, frame.Column)));
    }

    private static bool ValidLocations(WorkspaceRunDiagnosticLocations locations)
    {
        if (locations.Items.Count > MaximumLocations) return false;
        var seen = new HashSet<(string File, uint Line, uint Column, string Code)>();
        foreach (var position in locations.Items)
        {
            if (position.Line is < 1 or > 1_000_000 || position.Column is < 1 or > 1_000_000 ||
                !ErrorCode().IsMatch(position.Code) || !ValidPath(position.File, SourceSuffixes) ||
                !seen.Add((position.File, position.Line, position.Column, position.Code)))
                return false;
        }
        return true;
    }

    private static bool ValidPath(string path, string[] suffixes) =>
        suffixes.Any(suffix => path.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) && SafeRelativePath(path);

    internal static bool SafeRelativePath(string path) =>
        Encoding.UTF8.GetByteCount(path) <= MaximumPathBytes &&
        path.EnumerateRunes().All(character => Rune.IsLetterOrDigit(character) || Rune.IsNumber(character) ||
            character.Value is ' ' or '/' or '.' or '_' or '-' or '+' or '(' or ')') &&
        path.Split('/').All(part => part.Length != 0 && part is not ("." or "..") &&
            part[0] != ' ' && part[^1] != ' ');

    private static bool SortedUnique(IEnumerable<string> values, Func<string, bool> allowed)
    {
        string? previous = null;
        foreach (var value in values)
        {
            if (!allowed(value) || string.CompareOrdinal(previous, value) >= 0) return false;
            previous = value;
        }
        return true;
    }

    [GeneratedRegex(@"\A(?:MSB|CS|NETSDK|NU|VSTEST)[0-9]{4,5}\z", RegexOptions.CultureInvariant)]
    private static partial Regex ErrorCode();

    internal static bool IsErrorCode(string value) => ErrorCode().IsMatch(value);
}
