using System.Net;
using System.Net.Http.Headers;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using WhaleDeck.Application.Sites;

namespace WhaleDeck.Infrastructure.Sites;

public sealed partial class WebsiteAcmeClient : IWebsiteAcmeClient, IDisposable
{
    private readonly Uri directory;
    private readonly HttpClient http;

    public WebsiteAcmeClient() : this(new Uri("https://acme-v02.api.letsencrypt.org/directory")) { }

    // Test servers are selected by the integration assembly, never by an HTTP request.
    internal WebsiteAcmeClient(Uri directory, HttpMessageHandler? handler = null)
    {
        this.directory = directory;
        http = new HttpClient(handler ?? new SocketsHttpHandler
        {
            UseProxy = false, UseCookies = false, AllowAutoRedirect = false, ConnectTimeout = TimeSpan.FromSeconds(8),
            MaxResponseHeadersLength = 32, MaxConnectionsPerServer = 4, PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            SslOptions = new SslClientAuthenticationOptions
            {
                CertificateChainPolicy = new X509ChainPolicy
                {
                    DisableCertificateDownloads = true, RevocationMode = X509RevocationMode.NoCheck,
                    ApplicationPolicy = { new Oid("1.3.6.1.5.5.7.3.1") }
                }
            }
        }) { Timeout = Timeout.InfiniteTimeSpan };
    }

    public void Dispose() => http.Dispose();

    private Uri Endpoint(string? text)
    {
        if (text is not { Length: > 0 and <= 2048 } || !Uri.TryCreate(text, UriKind.Absolute, out var uri) ||
            uri.Scheme != "https" || uri.Host != directory.Host || uri.Port != directory.Port ||
            uri.UserInfo.Length != 0 || uri.Fragment.Length != 0 || !uri.IsWellFormedOriginalString() ||
            uri.AbsoluteUri != text) throw Failure("ENDPOINT_INVALID");
        return uri;
    }

    private sealed record Reply(HttpStatusCode Status, byte[] Body, string? Location, string? Nonce,
        TimeSpan Retry, string? MediaType)
    {
        internal JsonElement Json()
        {
            if (MediaType is not ("application/json" or "application/problem+json")) throw Failure("CONTENT_TYPE");
            try
            {
                using var doc = JsonDocument.Parse(Body, new JsonDocumentOptions { MaxDepth = 16, AllowDuplicateProperties = false });
                if (doc.RootElement.ValueKind != JsonValueKind.Object) throw Failure("RESPONSE_INVALID");
                return doc.RootElement.Clone();
            }
            catch (JsonException) { throw Failure("RESPONSE_INVALID"); }
        }
    }

    private async Task<Reply> SendAsync(HttpMethod method, Uri uri, byte[]? body, CancellationToken token,
        Func<Uri, CancellationToken, Task>? onCreated = null)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        using var request = new HttpRequestMessage(method, uri);
        request.Headers.UserAgent.ParseAdd("WhaleDeck-ACME/1.0");
        if (body is not null)
        {
            request.Content = new ByteArrayContent(body);
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/jose+json");
        }
        try
        {
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if (onCreated is not null && response.StatusCode == HttpStatusCode.Created)
            {
                if (!response.Headers.TryGetValues("Location", out var locations) || locations.Count() != 1)
                    throw Failure("ENDPOINT_INVALID");
                await onCreated(Endpoint(locations.Single()), timeout.Token);
            }
            if (response.Content.Headers.ContentEncoding.Count != 0 ||
                response.Content.Headers.ContentLength > WebsiteCertificateMaterial.MaximumChainPemCharacters)
                throw Failure("RESPONSE_INVALID");
            await response.Content.LoadIntoBufferAsync(WebsiteCertificateMaterial.MaximumChainPemCharacters, timeout.Token);
            var data = await response.Content.ReadAsByteArrayAsync(timeout.Token);
            var retry = response.Headers.RetryAfter;
            var delay = retry?.Delta ?? retry?.Date - DateTimeOffset.UtcNow ?? TimeSpan.FromSeconds(2);
            var nonce = response.Headers.TryGetValues("Replay-Nonce", out var values) ? values.SingleOrDefault() : null;
            return new(response.StatusCode, data, response.Headers.Location?.OriginalString, nonce,
                delay < TimeSpan.FromSeconds(1) ? TimeSpan.FromSeconds(1) : delay,
                response.Content.Headers.ContentType?.MediaType);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { throw Failure("TIMEOUT"); }
        catch (Exception error) when (error is HttpRequestException or IOException) { throw Failure("UNAVAILABLE"); }
    }

    private static string Encode(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static object Jwk(ECDsa account)
    {
        var key = account.ExportParameters(false);
        if (key.Curve.Oid.Value != ECCurve.NamedCurves.nistP256.Oid.Value || key.Q.X?.Length != 32 || key.Q.Y?.Length != 32)
            throw Failure("KEY_INVALID");
        // Ordinal member order for the RFC 7638 SHA-256 thumbprint.
        return new { crv = "P-256", kty = "EC", x = Encode(key.Q.X), y = Encode(key.Q.Y) };
    }

    private static bool Base64Url(string? value) => value is { Length: >= 1 and <= 512 } &&
        value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    private sealed class Session(WebsiteAcmeClient client, ECDsa key, Uri nonceUrl, Func<CancellationToken, Task> authorize)
    {
        private string? nextNonce;
        public async Task<Reply> PostAsync(Uri url, Uri? account, object? value, CancellationToken token,
            Func<Uri, CancellationToken, Task>? onCreated = null)
        {
            var payload = value is null ? "" : Encode(JsonSerializer.SerializeToUtf8Bytes(value));
            for (var attempt = 0; attempt < 4; attempt++)
            {
                await authorize(token);
                if (nextNonce is null)
                {
                    var head = await client.SendAsync(HttpMethod.Head, nonceUrl, null, token);
                    if (head.Status is not (HttpStatusCode.NoContent or HttpStatusCode.OK)) throw Failure("NONCE_UNAVAILABLE");
                    nextNonce = head.Nonce;
                }
                if (!Base64Url(nextNonce)) throw Failure("NONCE_INVALID");
                var nonce = nextNonce;
                nextNonce = null;
                object header = account is null ? new { alg = "ES256", jwk = Jwk(key), nonce, url = url.AbsoluteUri } :
                    new { alg = "ES256", kid = account.AbsoluteUri, nonce, url = url.AbsoluteUri };
                var encoded = Encode(JsonSerializer.SerializeToUtf8Bytes(header));
                var signature = Encode(key.SignData(Encoding.ASCII.GetBytes(encoded + "." + payload), HashAlgorithmName.SHA256,
                    DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
                var signed = JsonSerializer.SerializeToUtf8Bytes(new { @protected = encoded, payload, signature });
                await authorize(token);
                var reply = await client.SendAsync(HttpMethod.Post, url, signed, token, onCreated);
                nextNonce = reply.Nonce;
                if (reply.Status is HttpStatusCode.OK or HttpStatusCode.Created) return reply;
                if (reply.Status == HttpStatusCode.TooManyRequests) throw Failure("RATE_LIMITED");
                if (reply.Status != HttpStatusCode.BadRequest || Text(reply.Json(), "type") != "urn:ietf:params:acme:error:badNonce")
                    throw Failure("REQUEST_REJECTED");
            }
            throw Failure("NONCE_RETRY_LIMIT");
        }
    }
}
