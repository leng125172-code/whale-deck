namespace WhaleDeck.Domain.Entities;

public sealed class WebsiteAcmeAccountRecord
{
    public required string OwnerSubject { get; init; }
    public required string Authority { get; init; }
    public required byte[] ProtectedKey { get; init; }
    public DateTimeOffset CreatedAtUtc { get; init; }
}

public sealed class WebsiteAcmeOrderRecord
{
    public Guid Id { get; init; }
    public required string OwnerSubject { get; init; }
    public required string Authority { get; init; }
    public Guid CertificateId { get; init; }
    public required string RequestSha256 { get; init; }
    public required byte[] ProtectedRequest { get; init; }
    public byte[]? ProtectedKey { get; set; }
    public byte[]? ProtectedOrder { get; set; }
    public byte[]? ProtectedChain { get; set; }
    public string State { get; set; } = "Submitting";
    public byte[]? ProtectedVerification { get; set; }
    public bool VerificationFailed { get; set; }
    public Guid? Lease { get; set; }
    public DateTimeOffset? LeaseUntilUtc { get; set; }
    public DateTimeOffset CreatedAtUtc { get; init; }
    public DateTimeOffset UpdatedAtUtc { get; set; }
}

public sealed class WebsiteAcmeRenewalRecord
{
    public Guid CertificateId { get; init; }
    public required string OwnerSubject { get; init; }
    public Guid SourceOrderId { get; set; }
    public long CertificateVersion { get; set; }
    public long Revision { get; set; }
    public string State { get; set; } = "Disabled";
    public byte[]? ProtectedGrant { get; set; }
    public DateTimeOffset? DueAtUtc { get; set; }
    public Guid? Lease { get; set; }
    public DateTimeOffset? LeaseUntilUtc { get; set; }
}
