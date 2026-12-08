using System.Security.Cryptography;
using Google.Protobuf;
using WhaleDeck.Contracts.Agent.V1;

namespace WhaleDeck.Contracts;

public static class ReleaseAuditScanBinding
{
    public const uint ProtocolMinor = 101;
    public const string Capability = "security.release-audit.scan";
    public const string Service = "/whaledeck.agent.v1.ReleaseAuditScanService/";
    public const string Start = Service + "Start";
    public const string Observe = Service + "Observe";
    public const string Cancel = Service + "Cancel";
    public const int MaximumWireBytes = 1024;

    public static bool IsMethod(string method) => method is Start or Observe or Cancel;
    public static bool IsValid(ReleaseAuditScanRequest request) =>
        request.CalculateSize() <= MaximumWireBytes && IsHash(request.ReleaseSha256) &&
        Guid.TryParseExact(request.JobId, "N", out var job) && job != Guid.Empty && request.JobId == job.ToString("N");

    public static string Hash(ReleaseAuditScanRequest request) =>
        Convert.ToHexString(SHA256.HashData(request.ToByteArray()));

    public static string Payload(string expires, string nonce, string method, string hash) =>
        $"whaledeck-release-audit-scan-v1\n{expires}.{nonce}.{method}.{hash}";

    public static bool Matches(ReleaseAuditScanRequest request, ReleaseAuditScanReceipt receipt) =>
        request.JobId == receipt.JobId && request.ReleaseSha256 == receipt.ReleaseSha256 &&
        (receipt.State == "Succeeded" ? IsHash(receipt.ReportSha256) : receipt.ReportSha256.Length == 0) &&
        receipt.State switch
        {
            "Running" => receipt.Code == "RELEASE_SCAN_RUNNING",
            "Canceling" => receipt.Code == "RELEASE_SCAN_CANCEL_REQUESTED",
            "Canceled" => receipt.Code == "RELEASE_SCAN_CANCELED",
            "Succeeded" => receipt.Code == "RELEASE_SCAN_COMPLETED",
            "Failed" => receipt.Code is "RELEASE_SCAN_INPUT_UNAVAILABLE" or "RELEASE_SCAN_INPUT_INVALID" or "RELEASE_SCAN_SPACE_INSUFFICIENT"
                or "RELEASE_SCAN_EXECUTION_FAILED" or "RELEASE_SCAN_INTERRUPTED"
                or "RELEASE_SCAN_DATABASE_INVALID" or "RELEASE_SCAN_DATABASE_STALE" or "RELEASE_SCAN_EXCEPTION_INVALID",
            _ => false
        };

    private static bool IsHash(string value) =>
        value.Length == 64 && value.All(character => character is >= '0' and <= '9' or >= 'a' and <= 'f');
}
