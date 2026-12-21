using System.Security.Cryptography;
using Google.Protobuf;
using WhaleDeck.Contracts.Agent.V1;

namespace WhaleDeck.Contracts;

public static class ApplicationBackupExportBinding
{
    public const string Method = "/whaledeck.agent.v1.ApplicationBackupExportService/Download";
    public const string Capability = "applications.backup.export.v1";
    public static bool IsValid(ApplicationBackupExportRequest request) =>
        request.CalculateSize() <= 2048 && request.Slug.Length is >= 1 and <= 63 &&
        request.Slug[0] != '-' && request.Slug.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '-') &&
        ValidId(request.BackupId) && ValidId(request.RecordId) &&
        request.Checksum.Length == 64 && request.Checksum.All(char.IsAsciiHexDigitLower) &&
        request.ArchiveBytes is > 0 and <= 107374182400L &&
        !string.IsNullOrWhiteSpace(request.ActorSubject) && request.ActorSubject.Length <= 256 && !request.ActorSubject.Any(char.IsControl) &&
        !string.IsNullOrWhiteSpace(request.TraceId) && request.TraceId.Length <= 64 && !request.TraceId.Any(char.IsControl);

    private static bool ValidId(string value) =>
        Guid.TryParseExact(value, "N", out var id) && id != Guid.Empty && id.ToString("N") == value;

    public static string Hash(ApplicationBackupExportRequest request) =>
        Convert.ToHexString(SHA256.HashData(request.ToByteArray()));

    public static string Payload(string expires, string nonce, string method, string hash) =>
        $"{Capability}\n{expires}\n{nonce}\n{method}\n{hash}";
}
