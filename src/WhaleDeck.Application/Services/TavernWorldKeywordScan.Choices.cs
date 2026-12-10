using System.Text.Json;

namespace WhaleDeck.Application.Services;

public sealed partial class TavernWorldKeywordScan
{
    // One current time/random inspection per owner; bounded serialized contents and
    // owner count. Every page still reloads the RR source and rechecks access.
    private sealed record ChoiceInspection(string SourceHash, TavernWorldKeywordScanResult Result, long Created, int Bytes, TimeProvider Clock);
    private static readonly Dictionary<string, ChoiceInspection> ChoiceInspections = new(StringComparer.Ordinal);
    private const int ChoiceInspectionBytes = 16 * 1024 * 1024;
    private static int choiceInspectionBytes;

    private static void ExpireChoices()
    {
        foreach (var owner in ChoiceInspections.Where(row => row.Value.Clock.GetElapsedTime(row.Value.Created) >= TimeSpan.FromMinutes(2)).Select(row => row.Key).ToArray())
            RemoveChoice(owner);
    }

    private static void RemoveChoice(string owner)
    {
        if (ChoiceInspections.Remove(owner, out var removed)) choiceInspectionBytes -= removed.Bytes;
    }

    private static TavernWorldKeywordScanResult? ReadChoiceInspection(string owner, string hash, string snapshot)
    {
        lock (ScanLock)
        {
            ExpireChoices();
            return ChoiceInspections.TryGetValue(owner, out var cached) && cached.SourceHash == hash && cached.Result.SnapshotHash == snapshot
                ? cached.Result : null;
        }
    }

    private static void SaveChoiceInspection(string owner, string hash, TavernWorldKeywordScanResult result, TimeProvider clock)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(result).Length;
        if (bytes > ChoiceInspectionBytes) throw Limit();
        lock (ScanLock)
        {
            ExpireChoices(); RemoveChoice(owner);
            while (ChoiceInspections.Count >= 32 || choiceInspectionBytes + bytes > ChoiceInspectionBytes)
                RemoveChoice(ChoiceInspections.MaxBy(row => row.Value.Clock.GetElapsedTime(row.Value.Created)).Key);
            ChoiceInspections.Add(owner, new(hash, result, clock.GetTimestamp(), bytes, clock));
            choiceInspectionBytes += bytes;
        }
    }
}
