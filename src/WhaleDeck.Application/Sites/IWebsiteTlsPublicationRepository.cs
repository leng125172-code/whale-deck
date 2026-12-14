using WhaleDeck.Application.Models;

namespace WhaleDeck.Application.Sites;

/// <summary>Confirmed execution using an installed, explicitly TLS-capable Agent policy.</summary>
public interface IWebsiteTlsPublicationRepository
{
    Task<WebsitePublicationView> ConfirmTlsAsync(TerminalActor actor, WebsitePublicationPlanClaims claims,
        WebsitePublicationPolicy policy, Func<CancellationToken, Task> authorize, CancellationToken token);
    Task<WebsitePublicationLease> StartTlsAsync(TerminalActor actor, Guid id, long version,
        WebsitePublicationPolicy policy, Func<CancellationToken, Task> authorize, CancellationToken token);
}
