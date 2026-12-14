using Grpc.Core;
using Google.Protobuf.WellKnownTypes;
using WhaleDeck.Application.Sites;
using WhaleDeck.Contracts;
using Rpc = WhaleDeck.Contracts.Agent.V1;

namespace WhaleDeck.Infrastructure.Agent;

public sealed partial class AgentGateway : IWebsitePublicationCertificateGateway
{
    public async Task<WebsiteCertificateStageReceipt> StageCertificateAsync(WebsitePublicationCertificateStage stage, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(stage);
        stage.RequireCurrent(TimeProvider.System);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token); timeout.CancelAfter(TimeSpan.FromSeconds(5));
        var capabilities = await _agent.GetCapabilitiesAsync(new Empty(), cancellationToken: timeout.Token);
        if (!WebsiteCertificateStageBinding.IsSupported(capabilities))
            throw new RpcException(new(StatusCode.Unimplemented, "WEBSITE_CERTIFICATE_STAGE_UNAVAILABLE"));
        var request = WebsitePublicationWire.CertificateStage(stage);
        var client = new Rpc.WebsitePublicationService.WebsitePublicationServiceClient(_channel);
        var reply = await client.StageCertificateAsync(request, WebsitePublicationHeaders(WebsiteCertificateStageBinding.Method, request),
            deadline: DateTime.UtcNow.AddSeconds(45), cancellationToken: token);
        var expected = stage.Expected;
        if (reply.CalculateSize() > WebsitePublicationBinding.MaximumReplyBytes || reply.RequestBodySha256 != WebsitePublicationBinding.Hash(request) ||
            reply.OperationId != expected.OperationId.ToString("N") || reply.RuntimeInstanceId != expected.InstanceId ||
            reply.TargetGeneration != expected.TargetGeneration || reply.CertificateId != expected.CertificateId.ToString("N") ||
            reply.CertificateVersion != expected.CertificateVersion || reply.PublicSha256 != expected.PublicSha256 || reply.State is not ("Stored" or "Present"))
            throw WebsiteReceiptInvalid();
        stage.RequireCurrent(TimeProvider.System);
        var receipt = new WebsiteCertificateStageReceipt(expected.OperationId, expected.InstanceId, expected.TargetGeneration,
            expected.CertificateId, expected.CertificateVersion, expected.PublicSha256, reply.State);
        stage.RequireReceipt(receipt); return receipt;
    }
}

public static partial class WebsitePublicationWire
{
    public static Rpc.WebsiteCertificateStageRequest CertificateStage(WebsitePublicationCertificateStage stage)
    {
        ArgumentNullException.ThrowIfNull(stage);
        var request = new Rpc.WebsiteCertificateStageRequest
        {
            SchemaVersion = 1, Publication = Request(stage.Dispatch), PlanJson = stage.PlanJson, PlanSha256 = stage.PlanSha256,
            CreatedAtUtcTicks = stage.CreatedAtUtc.UtcTicks, ExpiresAtUtcTicks = stage.ExpiresAtUtc.UtcTicks,
            ConfirmedAtUtcTicks = stage.ConfirmedAtUtc.UtcTicks, StartedAtUtcTicks = stage.StartedAtUtc.UtcTicks,
            LeaseExpiresAtUtcTicks = stage.LeaseExpiresAtUtc.UtcTicks, DeliveryJson = stage.DeliveryJson, DeliverySha256 = stage.DeliverySha256
        };
        if (!WebsiteCertificateStageBinding.IsValid(request)) throw WebsitePublicationData.Invalid();
        return request;
    }
}
