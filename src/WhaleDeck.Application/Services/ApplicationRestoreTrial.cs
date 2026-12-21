using System.Globalization;
using System.Text.Json;
using WhaleDeck.Application.Abstractions;

namespace WhaleDeck.Application.Services;

public sealed record ApplicationRestoreTrial(Guid RecordId, Guid BackupId, string Checksum, long ArchiveBytes)
{
    public const string Action = "rehearse-restore";
    public const string JobType = "applications." + Action;

    // Cancellation is recorded separately so the Worker can keep tracking the active operation.
    internal static string VisibleState(WhaleDeck.Domain.Entities.OperationJob job) =>
        job.JobType == JobType && job.CancelRequestedAtUtc is not null && job.State is "Queued" or "Running" or "Waiting"
            ? "CancelRequested" : job.State;

    public static ApplicationRestoreTrial? Parse(IReadOnlyDictionary<string, string> fields)
    {
        if (fields.Count != 4 ||
            !fields.TryGetValue("recordId", out var record) || !Guid.TryParseExact(record, "D", out var recordId) ||
            recordId == Guid.Empty || recordId.ToString("D") != record ||
            !fields.TryGetValue("backupId", out var backup) || !Guid.TryParseExact(backup, "N", out var backupId) ||
            backupId == Guid.Empty || backupId.ToString("N") != backup ||
            !fields.TryGetValue("checksum", out var checksum) || checksum is not { Length: 64 } ||
            !checksum.All(char.IsAsciiHexDigitLower) ||
            !fields.TryGetValue("archiveBytes", out var text) ||
            !long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var bytes) ||
            bytes is <= 0 or > 107374182400L || bytes.ToString(CultureInfo.InvariantCulture) != text) return null;
        return new(recordId, backupId, checksum, bytes);
    }

    public static async Task<bool> AuthorizedAsync(IApplicationBackupExportRepository? repository, string? resource,
        IReadOnlyDictionary<string, string>? fields, CancellationToken token)
    {
        if (repository is null || fields is null || Parse(fields) is not { } trial) return false;
        var source = await repository.ResolveAsync(trial.RecordId, DateTimeOffset.UtcNow, token);
        return source is not null && source.Id == trial.RecordId && source.JobId == trial.BackupId &&
            source.Checksum == trial.Checksum && source.ArchiveBytes == trial.ArchiveBytes &&
            resource == "application:" + source.Slug;
    }

    // Keep the completion result independent of the archive's paths and application configuration.
    public string Receipt(int files, long bytes, int namedVolumes)
    {
        if (files is < 3 or > 200000 || bytes is <= 0 or > 107374182400L || namedVolumes is < 0 or > 1024)
            throw new InvalidDataException("RESTORE_TRIAL_INVALID_RESULT");
        return JsonSerializer.Serialize(new { recordId = RecordId, backupId = BackupId.ToString("N"),
            checksum = Checksum, archiveBytes = ArchiveBytes, files, bytes, namedVolumes, temporaryFilesRemoved = true,
            applicationStarted = false, liveDataReplaced = false });
    }

    public bool Matches(string? json) => json is not null && json == ReadStoredReceipt(json);

    // PostgreSQL jsonb changes key order and whitespace. Only expose fields rebuilt from a matching receipt.
    internal string? ReadStoredReceipt(string? json)
    {
        if (json is not { Length: > 0 and < 1024 }) return null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var receipt = Receipt(root.GetProperty("files").GetInt32(), root.GetProperty("bytes").GetInt64(),
                root.GetProperty("namedVolumes").GetInt32());
            using var expected = JsonDocument.Parse(receipt);
            return JsonElement.DeepEquals(root, expected.RootElement) ? receipt : null;
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException
            or FormatException or InvalidDataException) { return null; }
    }
}
