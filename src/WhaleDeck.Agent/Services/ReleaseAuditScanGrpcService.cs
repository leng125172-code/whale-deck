using System.ComponentModel;
using System.Text.Json;
using Grpc.Core;
using WhaleDeck.Contracts;
using WhaleDeck.Contracts.Agent.V1;

namespace WhaleDeck.Agent.Services;

public sealed class ReleaseAuditScanGrpcService(BoundedProcessRunner processes)
    : ReleaseAuditScanService.ReleaseAuditScanServiceBase
{
    private static readonly HashSet<int> AcceptedExitCodes = [2];
    private static readonly SemaphoreSlim Starts = new(1, 1);
    private static readonly SemaphoreSlim Observations = new(2, 2);
    private static readonly SemaphoreSlim Cancellations = new(1, 1);

    public override Task<ReleaseAuditScanReceipt> Start(ReleaseAuditScanRequest request, ServerCallContext context) =>
        RunAsync(request, "start", Starts, context.CancellationToken);
    public override Task<ReleaseAuditScanReceipt> Observe(ReleaseAuditScanRequest request, ServerCallContext context) =>
        RunAsync(request, "observe", Observations, context.CancellationToken);
    public override Task<ReleaseAuditScanReceipt> Cancel(ReleaseAuditScanRequest request, ServerCallContext context) =>
        RunAsync(request, "cancel", Cancellations, context.CancellationToken);

    private async Task<ReleaseAuditScanReceipt> RunAsync(
        ReleaseAuditScanRequest request, string action, SemaphoreSlim slots, CancellationToken token)
    {
        if (!ReleaseAuditScanBinding.IsValid(request)) throw Error(StatusCode.InvalidArgument, "RELEASE_SCAN_REQUEST_INVALID");
        if (!await slots.WaitAsync(0, token)) throw Error(StatusCode.ResourceExhausted, "RELEASE_SCAN_BUSY");
        try
        {
            var result = await processes.RunAsync("/usr/bin/sudo",
                ["-n", "/usr/local/libexec/whaledeck-privileged", "release-scan", action, request.JobId, request.ReleaseSha256],
                null, TimeSpan.FromSeconds(20), "RELEASE_SCAN_HOST_UNAVAILABLE",
                action == "observe" ? token : CancellationToken.None, acceptedExitCodes: AcceptedExitCodes);
            return result.ExitCode == 0 ? Parse(request, result.StandardOutput) : throw (result.StandardError.Trim() switch
            {
                "RELEASE_SCAN_BUSY" => Error(StatusCode.ResourceExhausted, "RELEASE_SCAN_BUSY"),
                "RELEASE_SCAN_UNKNOWN" => Error(StatusCode.NotFound, "RELEASE_SCAN_UNKNOWN"),
                "RELEASE_SCAN_ID_CONFLICT" => Error(StatusCode.FailedPrecondition, "RELEASE_SCAN_ID_CONFLICT"),
                _ => Error(StatusCode.Unavailable, "RELEASE_SCAN_HOST_UNAVAILABLE")
            });
        }
        catch (OperationCanceledException) { throw Error(StatusCode.DeadlineExceeded, "RELEASE_SCAN_TIMEOUT"); }
        catch (Exception error) when (error is IOException or InvalidOperationException or Win32Exception or UnauthorizedAccessException)
        { throw Error(StatusCode.Unavailable, "RELEASE_SCAN_HOST_UNAVAILABLE"); }
        finally { slots.Release(); }
    }

    internal static ReleaseAuditScanReceipt Parse(ReleaseAuditScanRequest request, string output)
    {
        try
        {
            if (output.Length > ReleaseAuditScanBinding.MaximumWireBytes) throw new FormatException();
            using var document = JsonDocument.Parse(output, new JsonDocumentOptions { MaxDepth = 2 });
            var root = document.RootElement;
            var receipt = new ReleaseAuditScanReceipt
            {
                JobId = root.GetProperty("jobId").GetString()!,
                ReleaseSha256 = root.GetProperty("releaseSha256").GetString()!,
                State = root.GetProperty("state").GetString()!,
                Code = root.GetProperty("code").GetString()!
            };
            var hasReport = root.TryGetProperty("reportSha256", out var report);
            if (hasReport) receipt.ReportSha256 = report.GetString()!;
            if (hasReport != (receipt.State == "Succeeded") ||
                root.EnumerateObject().Count() != (hasReport ? 5 : 4) ||
                !ReleaseAuditScanBinding.Matches(request, receipt)) throw new FormatException();
            return receipt;
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or KeyNotFoundException or FormatException or ArgumentException)
        { throw Error(StatusCode.DataLoss, "RELEASE_SCAN_RECEIPT_INVALID"); }
    }

    private static RpcException Error(StatusCode status, string code) => new(new Status(status, code));
}
