namespace WhaleDeck.Application.Sites;

/// <summary>
/// Durable unpublished-site edits. Implementations serialize the whole local route catalog,
/// atomically persist the resource, typed bindings and immutable response revision, and replay
/// only the exact original owner/session/request. This is not a publish or authorization gateway.
/// </summary>
public interface IWebsiteDraftRepository
{
    Task<WebsiteDraftWriteResult> WriteAsync(WebsiteDraftWrite command, IReadOnlyList<SiteListener> protectedListeners,
        CancellationToken cancellationToken);
    Task<WebsiteDraftSnapshot?> FindOwnedAsync(string subject, Guid siteId, CancellationToken cancellationToken);
    Task<IReadOnlyList<WebsiteDraftSnapshot>> ListOwnedAsync(string subject, int take, CancellationToken cancellationToken);
    Task<WebsiteDraftSnapshot?> FindRevisionOwnedAsync(string subject, Guid siteId, long version, CancellationToken cancellationToken);
}
