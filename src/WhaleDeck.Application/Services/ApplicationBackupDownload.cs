using System.Runtime.CompilerServices;
using WhaleDeck.Application.Abstractions;
using WhaleDeck.Application.Models;

namespace WhaleDeck.Application.Services;

public sealed class ApplicationBackupDownload(IApplicationBackupExportRepository repository,
    IApplicationBackupExportGateway gateway, FileManagementService authorization, TimeProvider clock)
{
    public const long MaximumBytes = 107374182400L + 131072;

    public async IAsyncEnumerable<FileDownloadPart> ReadAsync(TerminalActor actor, Guid id, string expectedVersion,
        Func<Task<TerminalActor>> readLogin, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await authorization.AuthorizeAsync(actor, cancellationToken);
        var backup = await repository.ResolveAsync(id, clock.GetUtcNow(), cancellationToken);
        if (backup is null || backup.Checksum != expectedVersion)
        {
            await repository.AuditAsync(actor, id, null, "Rejected", cancellationToken);
            throw new KeyNotFoundException("APPLICATION_BACKUP_UNAVAILABLE");
        }
        await repository.AuditAsync(actor, id, backup.JobId, "Started", cancellationToken);
        var completed = false;
        var started = false;
        var ended = false;
        long length = 0;
        long count = 0;
        var lastCheck = clock.GetTimestamp();
        try
        {
            await Recheck();
            await foreach (var frame in gateway.ExportAsync(actor, backup, cancellationToken))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!started || clock.GetElapsedTime(lastCheck) >= TimeSpan.FromSeconds(6)) await Recheck();
                if (frame.Kind == "metadata" && !started &&
                    frame.Metadata is { Kind: "File", IsProtected: false } entry &&
                    entry.Name == backup.JobId.ToString("N") + ".tar" && entry.Version == expectedVersion &&
                    entry.SizeBytes > backup.ArchiveBytes && entry.SizeBytes <= backup.ArchiveBytes + 131072 &&
                    entry.SizeBytes % 10240 == 0)
                {
                    length = entry.SizeBytes;
                    started = true;
                }
                else if (frame.Kind == "chunk" && started && !ended && frame.Offset == count &&
                         frame.Data.Length is >= 1 and <= 32768 && count + frame.Data.Length <= length)
                    count += frame.Data.Length;
                else if (frame.Kind == "end" && started && !ended && count == length && frame.SizeBytes == length &&
                         frame.Version == expectedVersion) ended = true;
                else throw new FileTransferRejectedException();
                yield return frame;
            }
            if (!ended) throw new FileTransferRejectedException();
            // The HTTP consumer has checked all frames and the transport digest, holding the last block.
            await Recheck();
            completed = true;
        }
        finally
        {
            using var audit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await repository.AuditAsync(actor, id, backup.JobId, completed ? "Validated" : "Incomplete", audit.Token);
        }

        async Task Recheck()
        {
            var current = await readLogin();
            if (current.Subject != actor.Subject || current.LoginBinding != actor.LoginBinding)
                throw new UnauthorizedAccessException("APPLICATION_BACKUP_LOGIN_CHANGED");
            await authorization.AuthorizeAsync(current, cancellationToken);
            if (await repository.ResolveAsync(id, clock.GetUtcNow(), cancellationToken) != backup)
                throw new FileTransferRejectedException();
            lastCheck = clock.GetTimestamp();
        }
    }
}
