namespace WhaleDeck.Domain.Entities;

/// <summary>A non-renewable confirmation plan. Preparing it neither queues work nor reserves the host.</summary>
public sealed class WebsitePublicationPlan
{
    public Guid Id { get; init; }
    public Guid SiteId { get; init; }
    public Guid IdempotencyKey { get; init; }
    public required string ActorSubject { get; init; }
    public required string LoginBinding { get; init; }
    public required string RequestSha256 { get; init; }
    public required string PlanJson { get; init; }
    public required string PlanSha256 { get; init; }
    public DateTimeOffset CreatedAtUtc { get; init; }
    public DateTimeOffset ExpiresAtUtc { get; init; }
    public string State { get; set; } = "Ready";
    public DateTimeOffset? SettledAtUtc { get; set; }
}
