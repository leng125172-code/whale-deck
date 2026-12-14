namespace WhaleDeck.Domain.Entities;

/// <summary>Private encrypted material for one non-renewable publication plan. Never returned by website APIs.</summary>
public sealed class WebsitePublicationDelivery
{
    public Guid PlanId { get; init; }
    public required string EnvelopeJson { get; init; }
    public required string EnvelopeSha256 { get; init; }
    public DateTimeOffset CreatedAtUtc { get; init; }
    public DateTimeOffset ExpiresAtUtc { get; init; }
    public override string ToString() => "Website publication delivery [private context redacted]";
}
