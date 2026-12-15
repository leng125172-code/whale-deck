namespace WhaleDeck.Domain.Entities;

public sealed class WebsiteCertificateRecord
{
    public Guid Id { get; init; }
    public required string OwnerSubject { get; init; }
    public required string DisplayName { get; set; }
    public required string Origin { get; set; }
    public string State { get; set; } = "Active";
    public long Version { get; set; }
    public required string CertificateChainPem { get; set; }
    public required string InformationJson { get; set; }
    public required string PublicSha256 { get; set; }
    public byte[]? ProtectedKey { get; set; }
    public DateTimeOffset CreatedAtUtc { get; init; }
    public DateTimeOffset UpdatedAtUtc { get; set; }
}

public sealed class WebsiteCertificateChange
{
    public Guid Id { get; init; }
    public Guid CertificateId { get; init; }
    public required string OwnerSubject { get; init; }
    public Guid IdempotencyKey { get; init; }
    public required string LoginBinding { get; init; }
    public required string RequestSha256 { get; init; }
    public required string SnapshotJson { get; init; }
    public DateTimeOffset CreatedAtUtc { get; init; }
}

public sealed class WebsiteCertificateRevocation
{
    public required string OwnerSubject { get; init; }
    public required string Fingerprint { get; init; }
    public required Guid CertificateId { get; init; }
    public required long CertificateVersion { get; init; }
    public required DateTimeOffset ObservedAtUtc { get; init; }
}
