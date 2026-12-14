using System.Runtime.Versioning;
using System.Security.Cryptography;
using Grpc.Core;
using WhaleDeck.Application.Sites;
using WhaleDeck.Contracts;
using WhaleDeck.Contracts.Agent.V1;
using WhaleDeck.Domain.Entities;

namespace WhaleDeck.Agent.Services;

[SupportedOSPlatform("linux")]
public sealed partial class WebsitePublicationGrpcService
{
    public override Task<WebsiteCertificateStageReply> StageCertificate(WebsiteCertificateStageRequest request, ServerCallContext context) =>
        InSlot(ApplySlots, () => StageBound(request, context), context.CancellationToken);

    private async Task<WebsiteCertificateStageReply> StageBound(WebsiteCertificateStageRequest request, ServerCallContext context)
    {
        var frozen = request.Clone();
        if (!WebsiteCertificateStageBinding.IsValid(frozen)) throw new RpcException(new(StatusCode.PermissionDenied, "WEBSITE_CERTIFICATE_STAGE_INVALID"));
        var grant = Grant(frozen, context);
        var endpoint = await Host.OpenRequestAsync(grant, frozen.Publication, context, frozen);
        var lease = Lease(frozen.Publication, endpoint.Policy, new(frozen.ConfirmedAtUtcTicks, TimeSpan.Zero));
        lease.Intent.RootStartedAtUtc = new(frozen.StartedAtUtcTicks, TimeSpan.Zero);
        lease.Intent.LeaseExpiresAtUtc = new(frozen.LeaseExpiresAtUtcTicks, TimeSpan.Zero);
        var plan = new WebsitePublicationPlan
        {
            Id = lease.Intent.Id, SiteId = lease.Intent.SiteId, IdempotencyKey = lease.Intent.IdempotencyKey,
            ActorSubject = lease.Intent.ActorSubject, LoginBinding = lease.Intent.LoginBinding, RequestSha256 = lease.Intent.RequestSha256,
            PlanJson = frozen.PlanJson, PlanSha256 = frozen.PlanSha256, State = "Registered",
            CreatedAtUtc = new(frozen.CreatedAtUtcTicks, TimeSpan.Zero), ExpiresAtUtc = new(frozen.ExpiresAtUtcTicks, TimeSpan.Zero),
            SettledAtUtc = new(frozen.ConfirmedAtUtcTicks, TimeSpan.Zero)
        };
        var delivery = new WebsitePublicationDelivery { PlanId = plan.Id, CreatedAtUtc = plan.CreatedAtUtc, ExpiresAtUtc = plan.ExpiresAtUtc,
            EnvelopeJson = frozen.DeliveryJson, EnvelopeSha256 = frozen.DeliverySha256 };
        var actor = new Application.Models.TerminalActor(plan.ActorSubject, null, [], plan.LoginBinding, "private-certificate-stage", null);
        var stage = WebsitePublicationCertificateStage.Create(actor, lease, endpoint.Policy, plan, delivery, TimeProvider.System);
        using var cipher = OpenStageCipher();
        var receipt = await endpoint.StageCertificateAsync(stage, cipher, TimeProvider.System, context.CancellationToken);
        grant.Require(context, frozen);
        return new() { RequestBodySha256 = grant.BodySha256, OperationId = receipt.OperationId.ToString("N"),
            RuntimeInstanceId = receipt.InstanceId, TargetGeneration = receipt.TargetGeneration, CertificateId = receipt.CertificateId.ToString("N"),
            CertificateVersion = receipt.CertificateVersion, PublicSha256 = receipt.PublicSha256, State = receipt.State };
    }

    private WebsiteCertificateDeliveryCipher OpenStageCipher()
    {
        byte[]? secret = null;
        try
        {
            var path = configuration["Agent:CapabilityKeyFile"] ?? "/etc/whaledeck/agent-capability.key";
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (file.Length is < 32 or > 4096) throw new InvalidOperationException("WEBSITE_CERTIFICATE_DELIVERY_UNAVAILABLE");
            secret = new byte[checked((int)file.Length)]; file.ReadExactly(secret);
            if (file.ReadByte() != -1) throw new InvalidOperationException("WEBSITE_CERTIFICATE_DELIVERY_UNAVAILABLE");
            return new(secret);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or CryptographicException)
        { throw new InvalidOperationException("WEBSITE_CERTIFICATE_DELIVERY_UNAVAILABLE"); }
        finally { if (secret is not null) CryptographicOperations.ZeroMemory(secret); }
    }
}
