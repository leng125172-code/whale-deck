namespace WhaleDeck.Domain.Entities;

/// <summary>One local host's confirmed generation and durable exclusive publication fence.</summary>
public sealed class WebsitePublicationHost
{
    public int Id { get; init; } = 1;
    public long Version { get; set; }
    public long PublishedVersion { get; set; }
    public string Generation { get; set; } = new('0', 64);
    public string? HostResourceId { get; set; }
    public string? ContentRootId { get; set; }
    public string? RuntimeInstanceId { get; set; }
    public string? TopologySha256 { get; set; }
    public Guid? ActiveIntentId { get; set; }
}

/// <summary>References the last confirmed immutable draft revision, independently of current edits.</summary>
public sealed class WebsitePublishedSite
{
    public Guid SiteId { get; init; }
    public Guid DraftRevisionId { get; set; }
    public Guid LastIntentId { get; set; }
    public long Version { get; set; }
    public long HostPublishedVersion { get; set; }
    public bool IsActive { get; set; }
    public DateTimeOffset UpdatedAtUtc { get; set; }
}

public sealed class WebsitePublicationIntent
{
    public Guid Id { get; init; }
    public Guid SiteId { get; init; }
    public Guid DraftRevisionId { get; init; }
    public Guid IdempotencyKey { get; init; }
    public required string ActorSubject { get; init; }
    public required string LoginBinding { get; init; }
    public required string TraceId { get; init; }
    public required string Action { get; init; }
    public required string RequestSha256 { get; init; }
    public required string HostResourceId { get; init; }
    public required string ContentRootId { get; init; }
    public required string RuntimeInstanceId { get; init; }
    public required string TopologySha256 { get; init; }
    public long ExpectedHostVersion { get; init; }
    public long ExpectedPublishedVersion { get; init; }
    public required string PreviousGeneration { get; init; }
    public required string TargetGeneration { get; init; }
    public required string AllocationJson { get; init; }
    public required string BeforeJson { get; init; }
    public required string BeforeSha256 { get; init; }
    public required string TargetJson { get; init; }
    public required string TargetSha256 { get; init; }
    public string State { get; set; } = "Queued";
    public long Version { get; set; }
    public Guid? LeaseToken { get; set; }
    public DateTimeOffset? LeaseExpiresAtUtc { get; set; }
    public DateTimeOffset CreatedAtUtc { get; init; }
    public DateTimeOffset? RootStartedAtUtc { get; set; }
    public DateTimeOffset? CompletedAtUtc { get; set; }
    public string? ResultCode { get; set; }
    public string? EvidenceJson { get; set; }
    public string? EvidenceSha256 { get; set; }
}

/// <summary>Append-only lifecycle, with exact immutable intent and result evidence hashes.</summary>
public sealed class WebsitePublicationEvent
{
    public Guid IntentId { get; init; }
    public long Sequence { get; init; }
    public required string State { get; init; }
    public required string MessageCode { get; init; }
    public required string RequestSha256 { get; init; }
    public string? EvidenceSha256 { get; init; }
    public DateTimeOffset CreatedAtUtc { get; init; }
}
