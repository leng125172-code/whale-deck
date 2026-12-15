namespace WhaleDeck.Domain.Entities;

/// <summary>One explicit local homepage check per published site. Cleared on replacement or stop.</summary>
public sealed class WebsiteAvailabilityMonitor
{
    public Guid SiteId { get; init; }
    public required string OwnerSubject { get; init; }
    public long PublishedVersion { get; init; }
    public long Revision { get; set; }
    public int ListenerIndex { get; set; }
    public int HostnameIndex { get; set; }
    public byte[]? ProtectedGrant { get; set; }
    public DateTimeOffset? DueAtUtc { get; set; }
    public Guid? Lease { get; set; }
    public DateTimeOffset? LeaseUntilUtc { get; set; }
    public DateTimeOffset? CheckedAtUtc { get; set; }
    public string State { get; set; } = "Disabled";
    public int ConsecutiveFailures { get; set; }
    public string? LastResult { get; set; }
    public int? LastStatus { get; set; }
    public string? IssueCode { get; set; }
    public DateTimeOffset? PausedAtUtc { get; set; }
}
