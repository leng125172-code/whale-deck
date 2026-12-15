namespace WhaleDeck.Application.Sites;

/// <summary>
/// Durable unpublished-site edits. Implementations serialize the whole local route catalog,
/// atomically persist the resource, typed bindings and immutable response revision, and replay
/// only the exact original owner/session/request. This is not a publish or authorization gateway.
/// The mandatory server-side authorization callback runs under the transaction gate and again
/// before commit, including replay. It must be bound to the current request's actor, never browser input.
/// </summary>
public interface IWebsiteDraftRepository
{
    Task<WebsiteDraftWriteResult> WriteAsync(WebsiteDraftWrite command, IReadOnlyList<SiteListener> protectedListeners,
        Func<CancellationToken, Task> revalidateAuthorization, CancellationToken cancellationToken);
    Task<WebsiteDraftSaveReceipt?> FindSaveAsync(string subject, string loginBinding, Guid siteId, Guid key,
        CancellationToken cancellationToken);
    Task<WebsiteDraftSnapshot?> FindOwnedAsync(string subject, Guid siteId, CancellationToken cancellationToken);
    Task<IReadOnlyList<WebsiteDraftSnapshot>> ListOwnedAsync(string subject, int take, CancellationToken cancellationToken);
    Task<WebsiteDraftSnapshot?> FindRevisionOwnedAsync(string subject, Guid siteId, long version, CancellationToken cancellationToken);
}
