using WhaleDeck.Application.Models;
using WhaleDeck.Domain.Entities;

namespace WhaleDeck.Application.Sites;

public sealed record WebsiteCertificateStageReceipt(Guid OperationId, string InstanceId, string TargetGeneration,
    Guid CertificateId, long CertificateVersion, string PublicSha256, string State);

public interface IWebsitePublicationCertificateGateway
{
    Task<WebsiteCertificateStageReceipt> StageCertificateAsync(WebsitePublicationCertificateStage stage, CancellationToken token);
}

public interface IWebsitePublicationCertificateSource
{
    Task<WebsitePublicationCertificateStage> ReadCertificateStageAsync(TerminalActor actor, Guid id, Guid leaseToken,
        WebsitePublicationPolicy policy, Func<CancellationToken, Task> authorize, CancellationToken token);
}

/// <summary>Private, frozen certificate delivery. This does not authorize a reload or relax the TLS execution guard.</summary>
public sealed class WebsitePublicationCertificateStage
{
    public WebsitePublicationDispatch Dispatch { get; }
    public string PlanJson { get; }
    public string PlanSha256 { get; }
    public DateTimeOffset CreatedAtUtc { get; }
    public DateTimeOffset ExpiresAtUtc { get; }
    public DateTimeOffset ConfirmedAtUtc { get; }
    public DateTimeOffset StartedAtUtc { get; }
    public DateTimeOffset LeaseExpiresAtUtc { get; }
    public string DeliveryJson { get; }
    public string DeliverySha256 { get; }
    public WebsiteCertificateDeliveryBinding Expected { get; }
    public WebsiteCertificateDeliveryEnvelope Envelope { get; }
    public override string ToString() => "Website certificate stage [private context redacted]";

    private WebsitePublicationCertificateStage(WebsitePublicationDispatch dispatch, WebsitePublicationPlan plan,
        WebsitePublicationDelivery delivery, WebsiteCertificateDeliveryEnvelope envelope, DateTimeOffset leaseExpires)
    {
        Dispatch = dispatch; PlanJson = plan.PlanJson; PlanSha256 = plan.PlanSha256; CreatedAtUtc = plan.CreatedAtUtc;
        ExpiresAtUtc = plan.ExpiresAtUtc; ConfirmedAtUtc = plan.SettledAtUtc!.Value; LeaseExpiresAtUtc = leaseExpires;
        StartedAtUtc = dispatch.StartedAtUtc;
        DeliveryJson = delivery.EnvelopeJson; DeliverySha256 = delivery.EnvelopeSha256;
        Expected = WebsitePublicationDeliveryData.Binding(plan); Envelope = envelope;
    }

    public static WebsitePublicationCertificateStage Create(TerminalActor actor, WebsitePublicationLease lease,
        WebsitePublicationPolicy policy, WebsitePublicationPlan plan, WebsitePublicationDelivery delivery, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(plan); ArgumentNullException.ThrowIfNull(clock);
        var dispatch = WebsitePublicationDispatch.ForCertificateStage(actor, lease, policy);
        var intent = lease.Intent;
        var now = clock.GetUtcNow();
        if (intent.State != "Executing" || intent.CompletedAtUtc is not null || intent.EvidenceJson is not null || intent.EvidenceSha256 is not null ||
            intent.LeaseExpiresAtUtc is not { } leaseExpires ||
            leaseExpires <= now || intent.RootStartedAtUtc > now || leaseExpires <= intent.RootStartedAtUtc ||
            plan.Id != dispatch.OperationId || plan.State != "Registered" || plan.SettledAtUtc is not { } confirmed ||
            confirmed < plan.CreatedAtUtc || confirmed >= plan.ExpiresAtUtc || confirmed > intent.RootStartedAtUtc ||
            plan.RequestSha256 != dispatch.RequestSha256 || plan.ActorSubject != actor.Subject || plan.LoginBinding != actor.LoginBinding)
            throw Invalid();
        var approval = WebsitePublicationApproval.Read(plan);
        if (approval.Action != "Publish" || approval.Tls is null ||
            WebsitePublicationApproval.From(approval.Command(actor), intent).Serialize() != plan.PlanJson)
            throw Invalid();
        var envelope = WebsitePublicationDeliveryData.Read(delivery, plan);
        envelope.Binding.RequireCurrent(clock);
        return new(dispatch, plan, delivery, envelope, leaseExpires);
    }

    public void RequireCurrent(TimeProvider clock)
    {
        Expected.RequireCurrent(clock);
        if (clock.GetUtcNow() >= LeaseExpiresAtUtc) throw Invalid();
    }

    public void RequireReceipt(WebsiteCertificateStageReceipt receipt)
    {
        ArgumentNullException.ThrowIfNull(receipt);
        if (receipt.OperationId != Expected.OperationId || receipt.InstanceId != Expected.InstanceId ||
            receipt.TargetGeneration != Expected.TargetGeneration || receipt.CertificateId != Expected.CertificateId ||
            receipt.CertificateVersion != Expected.CertificateVersion || receipt.PublicSha256 != Expected.PublicSha256 ||
            receipt.State is not ("Stored" or "Present")) throw Invalid();
    }
    private static InvalidOperationException Invalid() => new("WEBSITE_CERTIFICATE_STAGE_INVALID");
}
