namespace WhaleDeck.Application.Security;

public sealed record ReleaseAuditImage(string Target, string ManifestDigest, long Packages);

public sealed record ReleaseAuditSummary(
    string ReportSha256,
    string ReleaseSha256,
    string SourceRevision,
    string DatabaseRevision,
    string Architecture,
    string GeneratorVersion,
    string? ScannerVersion,
    DateTimeOffset? DatabaseBuiltAt,
    long SizeBytes,
    IReadOnlyList<ReleaseAuditImage> Images,
    string? ExceptionPolicySha256 = null);

public sealed record ReleaseAuditList(IReadOnlyList<ReleaseAuditSummary> Reports, int UnavailableReports);

public sealed record ReleaseAuditFindings(
    DateTimeOffset ScannedAt, int Matches, int OpenMatches, int ExceptedMatches, int MatchesWithFixes);

public sealed record ReleaseAuditDetail(ReleaseAuditSummary Report, ReleaseAuditFindings? Findings);

public sealed record ReleaseAuditDownload(ReleaseAuditSummary Report, Stream Content);

public interface IReleaseAuditCatalog
{
    Task<ReleaseAuditList> ListAsync(int take, CancellationToken cancellationToken);
    Task<ReleaseAuditDetail?> ReadAsync(string reportSha256, CancellationToken cancellationToken);
    Task<ReleaseAuditDownload?> OpenAsync(string reportSha256, CancellationToken cancellationToken);
}

public interface IReleaseAuditReadAudit
{
    Task RecordDownloadAsync(string subject, string traceId, string? sourceIp, ReleaseAuditSummary report,
        CancellationToken cancellationToken);
}
