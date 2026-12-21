using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using Google.Protobuf;
using Grpc.Core;
using WhaleDeck.Contracts;
using WhaleDeck.Contracts.Agent.V1;

namespace WhaleDeck.Agent.Services;

public sealed class ApplicationBackupExportGrpcService(ResourceRegistry registry)
    : ApplicationBackupExportService.ApplicationBackupExportServiceBase
{
    public override async Task Download(ApplicationBackupExportRequest request,
        IServerStreamWriter<FileDownloadFrame> responseStream, ServerCallContext context)
    {
        if (!ApplicationBackupExportBinding.IsValid(request))
            throw new RpcException(new Status(StatusCode.InvalidArgument, "BACKUP_EXPORT_INVALID"));
        var resource = registry.Require("whaledeck.apps", "export-backup");
        if (resource.ProtectionLevel != "Managed" || resource.AllowedActions?.Contains("export-backup") != true)
            throw new RpcException(new Status(StatusCode.PermissionDenied, "BACKUP_EXPORT_DENIED"));

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(context.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromMinutes(30));
        var receipt = await WithExportAsync(request.Slug, request.BackupId, request.Checksum, request.ArchiveBytes,
            (input, token) => SendAsync(request, input, responseStream, token), deadline.Token);
        await responseStream.WriteAsync(receipt, deadline.Token);
    }

    internal static async Task<T> WithExportAsync<T>(string slug, string backupId, string checksum, long archiveBytes,
        Func<Stream, CancellationToken, Task<T>> consume, CancellationToken token)
    {
        var start = new ProcessStartInfo("/usr/bin/sudo")
        {
            UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            ArgumentList = { "-n", "/usr/local/libexec/whaledeck-privileged", "application-backup-export",
                slug, backupId, checksum, archiveBytes.ToString(CultureInfo.InvariantCulture) }
        };
        using var process = Process.Start(start) ?? throw new InvalidOperationException("BACKUP_EXPORT_UNAVAILABLE");
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token);
        lifetime.CancelAfter(TimeSpan.FromMinutes(30));
        try
        {
            process.StandardInput.Close();
            var drain = process.StandardError.BaseStream.CopyToAsync(Stream.Null, lifetime.Token);
            var stream = process.StandardOutput.BaseStream;
            var receipt = await consume(stream, lifetime.Token);
            await process.WaitForExitAsync(lifetime.Token);
            await drain;
            if (process.ExitCode != 0) throw new InvalidOperationException("BACKUP_EXPORT_FAILED");
            return receipt;
        }
        finally
        {
            if (!process.HasExited)
            {
                process.StandardOutput.Close();
                try { process.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) { }
            }
        }
    }

    internal static async Task<FileDownloadFrame> SendAsync(ApplicationBackupExportRequest request, Stream source,
        IServerStreamWriter<FileDownloadFrame> output, CancellationToken token)
    {
        var header = new byte[8];
        await source.ReadExactlyAsync(header, token);
        var length = BinaryPrimitives.ReadInt64BigEndian(header);
        if (length <= request.ArchiveBytes || length > request.ArchiveBytes + 131072 || length % 10240 != 0)
            throw new InvalidDataException("BACKUP_EXPORT_LENGTH_INVALID");
        await output.WriteAsync(new FileDownloadFrame
        {
            Kind = "metadata",
            Metadata = new FileEntry { Kind = "File", Name = request.BackupId + ".tar", SizeBytes = length,
                Mode = "0600", Version = request.Checksum }
        }, token);
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[32768];
        long count = 0;
        while (count < length)
        {
            var size = (int)Math.Min(buffer.Length, length - count);
            await source.ReadExactlyAsync(buffer.AsMemory(0, size), token);
            digest.AppendData(buffer, 0, size);
            await output.WriteAsync(new FileDownloadFrame
                { Kind = "chunk", Data = ByteString.CopyFrom(buffer, 0, size), Offset = count }, token);
            count += size;
        }
        if (await source.ReadAsync(buffer.AsMemory(0, 1), token) != 0)
            throw new InvalidDataException("BACKUP_EXPORT_LENGTH_INVALID");
        return new FileDownloadFrame { Kind = "end", SizeBytes = count, Version = request.Checksum,
            Sha256 = Convert.ToHexString(digest.GetHashAndReset()) };
    }
}
