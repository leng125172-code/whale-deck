using WhaleDeck.Application.Models;

namespace WhaleDeck.Application.Sites;

/// <summary>Transactional metadata only. Authorization callbacks are mandatory, server-bound, and rechecked before commit.</summary>
public interface IWebsitePublicationRepository
{
    Task<WebsitePublicationView> EnqueueAsync(WebsitePublicationCommand command, IReadOnlyList<SiteListener> protectedListeners,
        Func<CancellationToken, Task> authorize, CancellationToken token);
    Task<WebsitePublicationLease> StartAsync(TerminalActor actor, Guid id, long version,
        Func<CancellationToken, Task> authorize, CancellationToken token);
    Task<WebsitePublicationLease> StartConfirmedAsync(TerminalActor actor, Guid id, long version,
        Func<CancellationToken, Task> authorize, CancellationToken token);
    Task<WebsitePublicationLease> ReadConfirmedExecutionAsync(TerminalActor actor, Guid id,
        Func<CancellationToken, Task> authorize, CancellationToken token);
    Task<WebsitePublicationView> FinishAsync(TerminalActor actor, Guid id, Guid leaseToken, WebsitePublicationReceipt receipt,
        Func<CancellationToken, Task> authorize, CancellationToken token);
    Task<WebsitePublicationView> CancelQueuedAsync(TerminalActor actor, Guid id, long version,
        Func<CancellationToken, Task> authorize, CancellationToken token);
    Task<WebsitePublicationView?> FindOwnedAsync(TerminalActor actor, Guid id, CancellationToken token);
}
