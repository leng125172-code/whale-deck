using WhaleDeck.Application.Models;

namespace WhaleDeck.Application.Abstractions;

public sealed record ApplicationBackupExport(Guid Id, Guid JobId, Guid ResourceId, string Slug, string Checksum, long ArchiveBytes);

public interface IApplicationBackupExportRepository
{
    Task<ApplicationBackupExport?> ResolveAsync(Guid id, DateTimeOffset now, CancellationToken cancellationToken);
    Task AuditAsync(TerminalActor actor, Guid id, Guid? job, string result, CancellationToken cancellationToken);
}

public interface IApplicationBackupExportGateway
{
    IAsyncEnumerable<FileDownloadPart> ExportAsync(TerminalActor actor, ApplicationBackupExport backup, CancellationToken cancellationToken);
}
