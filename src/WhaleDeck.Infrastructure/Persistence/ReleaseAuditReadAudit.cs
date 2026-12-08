using System.Text.Json;
using WhaleDeck.Application.Security;
using WhaleDeck.Domain.Entities;

namespace WhaleDeck.Infrastructure.Persistence;

public sealed class ReleaseAuditReadAudit(PlatformDbContext db, TimeProvider clock) : IReleaseAuditReadAudit
{
    public async Task RecordDownloadAsync(string subject, string traceId, string? sourceIp, ReleaseAuditSummary report,
        CancellationToken cancellationToken)
    {
        db.AuditEvents.Add(new AuditEvent
        {
            ActorSubject = subject,
            Action = "security.release-audit.download",
            TargetType = "release-audit",
            TargetId = report.ReportSha256,
            TraceId = traceId,
            SourceIp = sourceIp,
            Result = "Prepared",
            DetailJson = JsonSerializer.Serialize(new
            {
                releaseSha256 = report.ReleaseSha256,
                sourceRevision = report.SourceRevision,
                sizeBytes = report.SizeBytes,
                exceptionPolicySha256 = report.ExceptionPolicySha256
            }),
            OccurredAtUtc = clock.GetUtcNow()
        });
        await db.SaveChangesAsync(cancellationToken);
    }
}
