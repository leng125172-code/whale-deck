using WhaleDeck.Contracts.Agent.V1;

namespace WhaleDeck.Contracts;

public static class DevelopmentRunOutputBinding
{
    public const int MaximumItems = 48;
    public const int MaximumCount = 1_000_000;
    public const int MaximumSequence = 1_048_576;
    public const int MaximumReceiptBytes = 16 * 1024;

    public static bool IsValid(WorkspaceRunOutputLog value)
    {
        if (value.Items.Count is < 1 or > MaximumItems) return false;
        var sequence = value.Items[0].Sequence;
        if (sequence == 0 || sequence > 1 && !value.Limited) return false;
        uint elapsed = 0;
        foreach (var item in value.Items)
        {
            if (item.Sequence != sequence++ || item.Sequence > MaximumSequence ||
                item.ElapsedMs < elapsed || item.ElapsedMs > 3_610_000 || item.Stream is not ("stdout" or "stderr") ||
                !ValidDetails(item))
                return false;
            elapsed = item.ElapsedMs;
        }
        return true;
    }

    private static bool ValidDetails(WorkspaceRunOutputEvent item) => item.Kind switch
    {
        "CompilerError" or "CompilerWarning" => item.HasCode && !item.HasCount &&
            DevelopmentRunDiagnosticsBinding.IsErrorCode(item.Code),
        "TestsCollected" or "TestsPassed" or "TestsFailed" or "TestsSkipped" =>
            item.HasCount && !item.HasCode && item.Count <= MaximumCount,
        "RestoreStarted" or "RestoreCurrent" or "BuildSucceeded" or "BuildFailed" or "DetailHidden" =>
            !item.HasCode && !item.HasCount,
        _ => false
    };
}
