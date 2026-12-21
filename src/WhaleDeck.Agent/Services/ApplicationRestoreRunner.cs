using System.Buffers.Binary;
using System.Text.Json;
using WhaleDeck.Application.Services;

namespace WhaleDeck.Agent.Services;

internal static class ApplicationRestoreRunner
{
    private const string Tool = "/usr/local/libexec/whaledeck-restore-isolated.py";
    private static readonly SemaphoreSlim Gate = new(1, 1);

    internal static Task<string> RunAsync(BoundedProcessRunner runner, string slug, ApplicationRestoreTrial trial,
        CancellationToken token) => RehearseAsync(runner, Tool, slug, trial, (path, ct) =>
            ApplicationBackupExportGrpcService.WithExportAsync(slug, trial.BackupId.ToString("N"), trial.Checksum,
                trial.ArchiveBytes, (stream, cancellation) => SaveAsync(stream, path, trial.ArchiveBytes, cancellation), ct), token);

    // The exporter runs through the existing fixed helper. Only the unprivileged Agent reads the temporary copy.
    internal static async Task<long> SaveAsync(Stream input, string path, long archiveBytes, CancellationToken token)
    {
        var header = new byte[8];
        await input.ReadExactlyAsync(header, token);
        var length = BinaryPrimitives.ReadInt64BigEndian(header);
        if (!OperatingSystem.IsLinux() || length <= archiveBytes || length > archiveBytes + 131072 || length % 10240 != 0)
            throw new InvalidDataException("BACKUP_EXPORT_LENGTH_INVALID");
        var disk = new DriveInfo(Path.GetDirectoryName(path)!);
        const long reserve = 1073741824L + 16777216L;
        if (disk.AvailableFreeSpace < length + reserve) throw new IOException("RESTORE_SPACE_LOW");
        await using var output = new FileStream(path, new FileStreamOptions
        {
            Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None,
            UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite, Options = FileOptions.Asynchronous
        });
        var buffer = new byte[65536];
        for (long offset = 0; offset < length;)
        {
            if (offset % 16777216 == 0 && disk.AvailableFreeSpace < reserve) throw new IOException("RESTORE_SPACE_LOW");
            var block = buffer.AsMemory(0, (int)Math.Min(buffer.Length, length - offset));
            await input.ReadExactlyAsync(block, token);
            await output.WriteAsync(block, token);
            offset += block.Length;
        }
        if (await input.ReadAsync(buffer.AsMemory(0, 1), token) != 0) throw new InvalidDataException("BACKUP_EXPORT_LENGTH_INVALID");
        return length;
    }

    internal static async Task<string> RehearseAsync(BoundedProcessRunner runner, string tool, string slug,
        ApplicationRestoreTrial trial, Func<string, CancellationToken, Task<long>> export, CancellationToken token)
    {
        if (!await Gate.WaitAsync(0, token)) throw new InvalidOperationException("RESTORE_TRIAL_BUSY");
        try
        {
            var folder = Directory.CreateTempSubdirectory("whaledeck-restore-");
            try
            {
                var bundle = Path.Combine(folder.FullName, "backup.tar");
                var length = await export(bundle, token);
                if (new FileInfo(bundle).Length != length) throw new InvalidDataException();
                var id = trial.BackupId.ToString("N");
                var result = await runner.RunAsync("/usr/bin/python3", ["-IB", tool, "--from-bundle", bundle,
                    slug, id, trial.Checksum], null, TimeSpan.FromHours(2), "RESTORE_TRIAL_FAILED", token,
                    clearEnvironment: true);
                using var report = JsonDocument.Parse(result.StandardOutput);
                var row = report.RootElement;
                if (row.GetProperty("backupId").GetString() != id || row.GetProperty("checksum").GetString() != trial.Checksum ||
                    row.GetProperty("liveDataReplaced").GetBoolean() || row.GetProperty("applicationStarted").GetBoolean())
                    throw new InvalidDataException("RESTORE_TRIAL_INVALID_RESULT");
                var directory = row.GetProperty("directory").GetString();
                if (directory is null || !directory.StartsWith("isolated-", StringComparison.Ordinal) ||
                    directory != Path.GetFileName(directory) ||
                    await File.ReadAllTextAsync(Path.Combine(folder.FullName, directory, "verified.json"), token)
                        != result.StandardOutput.Trim()) throw new InvalidDataException("RESTORE_TRIAL_INVALID_RESULT");
                return trial.Receipt(row.GetProperty("files").GetInt32(), row.GetProperty("bytes").GetInt64(),
                    row.GetProperty("namedVolumes").GetInt32());
            }
            finally { folder.Delete(recursive: true); }
        }
        finally { Gate.Release(); }
    }
}
