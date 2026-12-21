using Microsoft.EntityFrameworkCore;
using WhaleDeck.Application.Abstractions;
using WhaleDeck.Application.Models;
using WhaleDeck.Application.Services;

namespace WhaleDeck.Infrastructure.Persistence;

public sealed class ApplicationBackupExportRepository(PlatformDbContext db) : IApplicationBackupExportRepository
{
    public async Task<ApplicationBackupExport?> ResolveAsync(Guid id, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var row = await (from backup in db.BackupRecords.AsNoTracking()
                         join app in db.ManagedResources on backup.InstanceResourceId equals app.Id
                         join job in db.OperationJobs on backup.JobId equals job.Id
                         where backup.Id == id && backup.Status == "Succeeded" && backup.ErrorCode == null &&
                             backup.VerifiedAtUtc != null && backup.CompletedAtUtc != null &&
                             (backup.ExpiresAtUtc == null || backup.ExpiresAtUtc > now) &&
                             app.ResourceType == "ComposeApplication" && app.ProtectionLevel == "Managed" &&
                             job.State == "Succeeded" && job.JobType == "applications.backup" &&
                             (job.ResourceId == null || job.ResourceId == app.Id)
                         select new { Backup = backup, app.ExternalId, job.ResultJson })
            .SingleOrDefaultAsync(cancellationToken);
        if (row is null || !ApplicationBackupVerification.Matches(row.Backup, row.ExternalId, row.ResultJson) ||
            row.Backup.SizeBytes is not (> 0 and <= 107374182400L)) return null;
        return new(id, row.Backup.JobId, row.Backup.InstanceResourceId, row.ExternalId["application:".Length..],
            row.Backup.Checksum!, row.Backup.SizeBytes.Value);
    }

    public async Task AuditAsync(TerminalActor actor, Guid id, Guid? job, string result, CancellationToken cancellationToken)
    {
        db.AuditEvents.Add(new()
        {
            ActorSubject = actor.Subject, Action = "applications.backup.download", TargetType = "application-backup",
            TargetId = id.ToString("D"), JobId = job, TraceId = actor.TraceId, SourceIp = actor.SourceIp, Result = result
        });
        await db.SaveChangesAsync(cancellationToken);
    }
}
