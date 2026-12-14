namespace WhaleDeck.Domain.Entities;

/// <summary>Permanent public hashes after an expired private envelope has been removed.</summary>
public sealed class WebsitePublicationDeliveryRetirement
{
    public Guid PlanId { get; init; }
    public required string EnvelopeSha256 { get; init; }
    public DateTimeOffset CreatedAtUtc { get; init; }
    public DateTimeOffset ExpiresAtUtc { get; init; }
    public DateTimeOffset RetiredAtUtc { get; init; }
    public Guid AuditEventId { get; init; }
}
