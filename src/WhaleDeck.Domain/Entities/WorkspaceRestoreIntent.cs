namespace WhaleDeck.Domain.Entities;

public sealed class WorkspaceRestoreIntent
{
    public Guid Id { get; init; }
    public Guid WorkspaceId { get; init; }
    public Guid ArchiveId { get; init; }
    public Guid VerificationId { get; init; }
    public required string ExecutionSubject { get; set; }
    public required string LoginBinding { get; set; }
    public string Phase { get; set; } = "Submit";
    public string? RequestSha256 { get; set; }
    public string? SubmissionSha256 { get; set; }
    public bool AuthorizationRequired { get; set; }
    public Guid? Lease { get; set; }
    public DateTimeOffset? LeaseUntilUtc { get; set; }
    public DateTimeOffset AvailableAtUtc { get; set; }
    public DateTimeOffset? FinishedAtUtc { get; set; }
}
