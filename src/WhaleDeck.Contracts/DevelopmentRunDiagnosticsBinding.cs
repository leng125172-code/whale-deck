using System.Text.RegularExpressions;
using WhaleDeck.Contracts.Agent.V1;

namespace WhaleDeck.Contracts;

public static partial class DevelopmentRunDiagnosticsBinding
{
    public const int MaximumReceiptBytes = 4096;
    private const ulong MaximumExactNumber = 9_007_199_254_740_991;
    private const uint ScanLimitBytes = 1024 * 1024;
    private const uint MaximumResourceSamples = 20_000;
    private const int MaximumErrorCodes = 32;

    private static readonly HashSet<string> Categories =
        ["NoSpace", "QuotaExceeded", "OutOfMemory", "RuntimeStartupFailure", "PermissionDenied", "ResourceUnavailable"];

    private static readonly HashSet<string> ResourceFields =
        ["memory.events:oom", "memory.events:oom_kill", "memory.events:max", "pids.events:max",
            "cpu.stat:usage_usec", "cpu.stat:nr_throttled", "cpu.stat:throttled_usec", "memory.peak:bytes"];

    public static bool IsValid(WorkspaceRunDiagnostics value) =>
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
        value.ResourceMaxima.All(item => ResourceFields.Contains(item.Key) && item.Value <= MaximumExactNumber);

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
}
