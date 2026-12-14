namespace WhaleDeck.Application.Sites;

/// <summary>System retention only; never publishes, renews a plan or reads decrypted key material.</summary>
public interface IWebsitePublicationDeliveryRetention
{
    Task<int> RetireAsync(int take, CancellationToken token);
}
