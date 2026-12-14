using WhaleDeck.Application.Models;

namespace WhaleDeck.Application.Sites;

/// <summary>Worker-only certificate transfer. No API Data Protection provider or public publishing action.</summary>
public sealed class WebsitePublicationCertificateStaging(WebsiteAuthorization authorization, IWebsitePublicationCertificateSource source,
    IWebsitePublicationCertificateGateway gateway, TimeProvider clock)
{
    public async Task<WebsiteCertificateStageReceipt> StageAsync(TerminalActor actor, Guid operationId, Guid leaseToken,
        WebsitePublicationPolicy policy, CancellationToken token)
    {
        await authorization.RequireAdministratorAsync(actor, token);
        var stage = await source.ReadCertificateStageAsync(actor, operationId, leaseToken, policy,
            ct => authorization.RequireAdministratorAsync(actor, ct), token);
        await authorization.RequireAdministratorAsync(actor, token);
        stage.RequireCurrent(clock);
        var receipt = await gateway.StageCertificateAsync(stage, token);
        stage.RequireReceipt(receipt);
        await authorization.RequireAdministratorAsync(actor, token);
        var current = await source.ReadCertificateStageAsync(actor, operationId, leaseToken, policy,
            ct => authorization.RequireAdministratorAsync(actor, ct), token);
        if (current.PlanSha256 != stage.PlanSha256 || current.DeliverySha256 != stage.DeliverySha256)
            throw new InvalidOperationException("WEBSITE_CERTIFICATE_STAGE_INVALID");
        current.RequireCurrent(clock);
        return receipt;
    }
}
