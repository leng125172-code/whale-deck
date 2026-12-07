namespace WhaleDeck.Domain.Entities;

public sealed class WorkspaceSessionRecord
{
    public Guid Id { get; init; }
    public Guid WorkspaceId { get; init; }
    public Guid? RunId { get; init; }
    public Guid InstanceId { get; init; }
    public required string TargetName { get; init; }
    public required string Kind { get; init; }
    public required string Origin { get; init; }
    public required string ActorSubject { get; init; }
    public required string LoginBinding { get; init; }
    public required string GrantSha256 { get; init; }
    public required string EnvironmentSha256 { get; init; }
    public long WorkspaceVersion { get; init; }
    public long LifecycleVersion { get; init; }
    public string State { get; set; } = "Issued";
    public DateTimeOffset CreatedAtUtc { get; init; }
    public DateTimeOffset GrantExpiresAtUtc { get; init; }
    public DateTimeOffset ExpiresAtUtc { get; init; }
    public DateTimeOffset? ClaimedAtUtc { get; set; }
    public DateTimeOffset? LeaseUntilUtc { get; set; }
    public DateTimeOffset? ClosedAtUtc { get; set; }
    public string? CloseCode { get; set; }
}
