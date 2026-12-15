namespace WhaleDeck.Application.Sites;

/// <summary>Bounded retrieval only. Callers must establish the certificate's trusted path before requesting URLs.</summary>
public interface IWebsiteCertificateCrlSource
{
    Task<byte[]> FetchAsync(Uri address, CancellationToken token);
}

public sealed class WebsiteCertificateCrlSourceException(string code) : Exception(code);
