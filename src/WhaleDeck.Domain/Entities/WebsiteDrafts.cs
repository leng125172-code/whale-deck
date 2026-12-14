namespace WhaleDeck.Domain.Entities;

/// <summary>A persisted, unpublished static site. Saving a draft never publishes a listener.</summary>
public sealed class WebsiteDraftRecord
{
    public Guid Id { get; init; }
    public required string OwnerSubject { get; init; }
    public required string ContentRootId { get; init; }
    public required string DisplayName { get; set; }
    public bool IsDefault { get; set; }
    public Guid? CertificateId { get; set; }
    public long? CertificateVersion { get; set; }
    public string? CertificatePublicSha256 { get; set; }
    public string State { get; set; } = "Draft";
    public long Version { get; set; }
    public long CatalogRevision { get; set; }
    public DateTimeOffset CreatedAtUtc { get; init; }
    public DateTimeOffset UpdatedAtUtc { get; set; }
    public DateTimeOffset? DeletedAtUtc { get; set; }
}

public sealed class WebsiteDraftListener
{
    public Guid SiteId { get; init; }
    public required string Address { get; init; }
    public int Port { get; init; }
    public bool UsesTls { get; init; }
}

public sealed class WebsiteDraftHostname
{
    public Guid SiteId { get; init; }
    public required string Name { get; init; }
}

/// <summary>Append-only result of one idempotent draft change, including its original response snapshot.</summary>
public sealed class WebsiteDraftRevision
{
    public Guid Id { get; init; }
    public Guid SiteId { get; init; }
    public Guid IdempotencyKey { get; init; }
    public required string ActorSubject { get; init; }
    public required string LoginBinding { get; init; }
    public required string TraceId { get; init; }
    public required string Action { get; init; }
    public long PreviousVersion { get; init; }
    public long SiteVersion { get; init; }
    public long CatalogRevision { get; init; }
    public required string RequestSha256 { get; init; }
    public required string SnapshotJson { get; init; }
    public required string SnapshotSha256 { get; init; }
    public DateTimeOffset CreatedAtUtc { get; init; }
}

/// <summary>One local-host catalog epoch; all draft route reservations share the same transaction gate.</summary>
public sealed class WebsiteCatalogState
{
    public int Id { get; init; } = 1;
    public long Revision { get; set; }
}
