using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using WhaleDeck.Application.Sites;

namespace WhaleDeck.Infrastructure.Sites;

public sealed partial class WebsiteAcmeClient
{
    public Uri DirectoryUrl => directory;

    private static InvalidOperationException Failure(string code) => new("WEBSITE_ACME_" + code);
    private static string Text(JsonElement obj, string name) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var value) &&
        value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 and <= 2048 } text
            ? text : throw Failure("RESPONSE_INVALID");

    private static JsonElement[] Items(JsonElement obj, string name)
    {
        if (!obj.TryGetProperty(name, out var array) || array.ValueKind != JsonValueKind.Array ||
            array.GetArrayLength() is < 1 or > 32) throw Failure("RESPONSE_INVALID");
        return array.EnumerateArray().ToArray();
    }

    private async Task<JsonElement> DirectoryAsync(CancellationToken token)
    {
        var reply = await SendAsync(HttpMethod.Get, directory, null, token);
        if (reply.Status != HttpStatusCode.OK) throw Failure("DIRECTORY_UNAVAILABLE");
        return reply.Json();
    }

    private string? Terms(JsonElement doc)
    {
        if (!doc.TryGetProperty("meta", out var meta)) return null;
        if (meta.ValueKind != JsonValueKind.Object) throw Failure("RESPONSE_INVALID");
        if (meta.TryGetProperty("externalAccountRequired", out var required) && required.ValueKind != JsonValueKind.False)
            throw Failure("EXTERNAL_ACCOUNT_REQUIRED");
        if (!meta.TryGetProperty("termsOfService", out _)) return null;
        var terms = Text(meta, "termsOfService");
        // Pebble publishes its test agreement inline. Never fetch or render it as a link.
        if (directory.IsLoopback && terms == "data:text/plain,Do%20what%20thou%20wilt") return terms;
        if (!Uri.TryCreate(terms, UriKind.Absolute, out var uri) || uri.Scheme != "https" || uri.UserInfo.Length != 0 ||
            !uri.IsWellFormedOriginalString()) throw Failure("TERMS_INVALID");
        return terms;
    }

    public async Task<string?> TermsAsync(CancellationToken token) => Terms(await DirectoryAsync(token));

    public async Task<WebsiteAcmeOrder> OrderAsync(ECDsa account, IReadOnlyList<string> domains, string? acceptedTerms,
        Func<CancellationToken, Task> authorize, CancellationToken token, Func<CancellationToken, Task>? beforeSubmit = null,
        Func<WebsiteAcmeOrder, CancellationToken, Task>? onReceipt = null)
    {
        var names = WebsiteAcmeNames.Normalize(domains);
        _ = Jwk(account);
        await authorize(token);
        var doc = await DirectoryAsync(token);
        if (Terms(doc) != acceptedTerms) throw Failure("TERMS_CHANGED");
        var session = new Session(this, account, Endpoint(Text(doc, "newNonce")), authorize);
        var registration = await session.PostAsync(Endpoint(Text(doc, "newAccount")), null,
            new { termsOfServiceAgreed = acceptedTerms is not null }, token);
        var kid = Endpoint(registration.Location);
        if (Text(registration.Json(), "status") != "valid") throw Failure("ACCOUNT_INVALID");
        var endpoint = Endpoint(Text(doc, "newOrder"));
        if (beforeSubmit is not null) await beforeSubmit(token);
        var order = await session.PostAsync(endpoint, kid,
            new { identifiers = names.Select(value => new { type = "dns", value }) }, token,
            onReceipt is null ? null : (address, ct) => onReceipt(new(kid, address), ct));
        if (order.Status != HttpStatusCode.Created) throw Failure("ORDER_INVALID");
        var result = new WebsiteAcmeOrder(kid, Endpoint(order.Location));
        ValidateOrder(order.Json(), names);
        return result;
    }

    // Re-read only the exact Location received for this newOrder. Never match by domain alone.
    public async Task CheckReceiptAsync(WebsiteAcmeOrder order, ECDsa account, IReadOnlyList<string> domains,
        Func<CancellationToken, Task> authorize, CancellationToken token)
    {
        var names = WebsiteAcmeNames.Normalize(domains);
        var kid = Endpoint(order.Account.OriginalString);
        var url = Endpoint(order.Order.OriginalString);
        await authorize(token);
        var doc = await DirectoryAsync(token);
        var session = new Session(this, account, Endpoint(Text(doc, "newNonce")), authorize);
        var reply = await session.PostAsync(url, kid, null, token);
        if (reply.Status != HttpStatusCode.OK || (reply.Location is not null && Endpoint(reply.Location) != url))
            throw Failure("ORDER_INVALID");
        var current = reply.Json();
        ValidateOrder(current, names);
        if (Text(current, "status") is not ("pending" or "ready")) throw Failure("ORDER_INVALID");
        await authorize(token);
    }

    private static string Dns(JsonElement identifier) => Text(identifier, "type") == "dns"
        ? Text(identifier, "value") : throw Failure("IDENTIFIER_INVALID");

    private static void ValidateOrder(JsonElement order, string[] names)
    {
        var received = Items(order, "identifiers").Select(Dns).Order(StringComparer.Ordinal);
        if (!received.SequenceEqual(names, StringComparer.Ordinal)) throw Failure("IDENTIFIER_INVALID");
    }

    public async Task<WebsiteCertificateMaterial> CompleteAsync(WebsiteAcmeOrder order, ECDsa account, ECDsa certificate,
        IReadOnlyList<string> domains, IWebsiteAcmeChallenges challenges, Func<CancellationToken, Task> authorize,
        CancellationToken token)
    {
        var names = WebsiteAcmeNames.Normalize(domains);
        var kid = Endpoint(order.Account.OriginalString);
        var url = Endpoint(order.Order.OriginalString);
        var thumbprint = Encode(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(Jwk(account))));
        if (thumbprint == Encode(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(Jwk(certificate)))))
            throw Failure("KEY_REUSE");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromMinutes(10));
        var ct = deadline.Token;
        await authorize(ct);
        var doc = await DirectoryAsync(ct);
        var session = new Session(this, account, Endpoint(Text(doc, "newNonce")), authorize);
        var reply = await session.PostAsync(url, kid, null, ct);
        var attempted = false;
        var finalized = false;
        for (var poll = 0; poll < 40; poll++)
        {
            var current = reply.Json();
            ValidateOrder(current, names);
            switch (Text(current, "status"))
            {
                case "pending" when !attempted && !finalized:
                    attempted = true;
                    var remaining = names.ToHashSet(StringComparer.Ordinal);
                    foreach (var item in Items(current, "authorizations"))
                    {
                        if (item.ValueKind != JsonValueKind.String) throw Failure("RESPONSE_INVALID");
                        await ValidateDomainAsync(session, kid, Endpoint(item.GetString()), remaining, thumbprint,
                            challenges, authorize, ct);
                    }
                    if (remaining.Count != 0) throw Failure("IDENTIFIER_INVALID");
                    break;
                case "ready" when !finalized:
                    finalized = true;
                    var request = new CertificateRequest(new X500DistinguishedName(""), certificate, HashAlgorithmName.SHA256);
                    var san = new SubjectAlternativeNameBuilder();
                    foreach (var name in names) san.AddDnsName(name);
                    request.CertificateExtensions.Add(san.Build(critical: true));
                    reply = await session.PostAsync(Endpoint(Text(current, "finalize")), kid,
                        new { csr = Encode(request.CreateSigningRequest()) }, ct);
                    continue;
                case "valid":
                    var issued = await session.PostAsync(Endpoint(Text(current, "certificate")), kid, null, ct);
                    await authorize(ct);
                    return Verify(issued, certificate, names, ct);
                case "processing" or "pending" or "ready":
                    await WaitAsync(reply, ct);
                    break;
                default: throw Failure("ORDER_INVALID");
            }
            reply = await session.PostAsync(url, kid, null, ct);
        }
        throw Failure("ORDER_PENDING");
    }

    private static Task WaitAsync(Reply reply, CancellationToken token) =>
        reply.Retry > TimeSpan.FromMinutes(2) ? throw Failure("RETRY_LATER") : Task.Delay(reply.Retry, token);

    private async Task ValidateDomainAsync(Session session, Uri kid, Uri uri, HashSet<string> remaining, string thumbprint,
        IWebsiteAcmeChallenges challenges, Func<CancellationToken, Task> authorize, CancellationToken token)
    {
        var reply = await session.PostAsync(uri, kid, null, token);
        var doc = reply.Json();
        var name = AuthorizationName(doc);
        if (!remaining.Remove(name)) throw Failure("IDENTIFIER_INVALID");
        var state = Text(doc, "status");
        if (state == "valid") return;
        if (state != "pending") throw Failure("AUTHORIZATION_INVALID");
        var options = Items(doc, "challenges").Where(item => Text(item, "type") == "http-01").ToArray();
        if (options.Length != 1) throw Failure("CHALLENGE_UNAVAILABLE");
        var challenge = options[0];
        var url = Endpoint(Text(challenge, "url"));
        var value = Text(challenge, "token");
        if (!Base64Url(value) || value.Length < 22) throw Failure("CHALLENGE_INVALID");
        await authorize(token);
        await using var lease = await challenges.PublishAsync(new(name, value, value + "." + thumbprint), token);
        switch (Text(challenge, "status"))
        {
            case "pending":
                reply = await session.PostAsync(url, kid, new { }, token);
                break;
            case "processing" or "valid": break;
            default: throw Failure("CHALLENGE_INVALID");
        }
        for (var poll = 0; poll < 40; poll++)
        {
            if (lease is IWebsiteHttp01Lease remote)
            {
                if (reply.Retry > TimeSpan.FromMinutes(2)) throw Failure("RETRY_LATER");
                var remainingDelay = reply.Retry;
                var interval = TimeSpan.FromSeconds(8);
                while (remainingDelay > TimeSpan.Zero)
                {
                    var delay = remainingDelay < interval ? remainingDelay : interval;
                    await Task.Delay(delay, token);
                    remainingDelay -= delay;
                    await authorize(token);
                    await remote.RefreshAsync(token);
                }
            }
            else await WaitAsync(reply, token);
            reply = await session.PostAsync(uri, kid, null, token);
            doc = reply.Json();
            if (AuthorizationName(doc) != name) throw Failure("IDENTIFIER_INVALID");
            switch (Text(doc, "status"))
            {
                case "valid": return;
                case "pending": break;
                default:
                    // Map protocol errors without copying challenges or CA response text into logs.
                    foreach (var item in Items(doc, "challenges"))
                    {
                        if (Text(item, "type") != "http-01" || !item.TryGetProperty("error", out var problem)) continue;
                        throw Failure(Text(problem, "type") switch
                        {
                            "urn:ietf:params:acme:error:connection" => "CHALLENGE_CONNECTION",
                            "urn:ietf:params:acme:error:dns" => "CHALLENGE_DNS",
                            "urn:ietf:params:acme:error:unauthorized" => "CHALLENGE_UNAUTHORIZED",
                            "urn:ietf:params:acme:error:caa" => "CHALLENGE_CAA",
                            _ => "CHALLENGE_REJECTED"
                        });
                    }
                    throw Failure("AUTHORIZATION_INVALID");
            }
        }
        throw Failure("AUTHORIZATION_PENDING");
    }

    private static string AuthorizationName(JsonElement doc)
    {
        if (!doc.TryGetProperty("identifier", out var identifier) ||
            doc.TryGetProperty("wildcard", out var wildcard) && wildcard.ValueKind != JsonValueKind.False)
            throw Failure("IDENTIFIER_INVALID");
        return Dns(identifier);
    }

    private static WebsiteCertificateMaterial Verify(Reply issued, ECDsa certificate, string[] names, CancellationToken token)
    {
        if (issued.MediaType != "application/pem-certificate-chain") throw Failure("CONTENT_TYPE");
        var pem = Encoding.ASCII.GetString(issued.Body);
        var report = new WebsiteCertificateChainCheck(TimeProvider.System).Check(pem, token);
        if (!report.SystemChainTrusted || report.BuiltChainSha256.Count < 2 || report.RevocationStatus == "Revoked")
            throw Failure("CHAIN_INVALID");
        var key = certificate.ExportPkcs8PrivateKey();
        WebsiteCertificateMaterial? result = null;
        try
        {
            result = WebsiteCertificateMaterial.ImportPkcs8(pem, key);
            if (!result.Information.DnsNames.SequenceEqual(names, StringComparer.Ordinal) ||
                result.Information.IpAddresses.Count != 0 || result.Information.Sha256 != report.LeafSha256)
                throw Failure("IDENTIFIER_INVALID");
            foreach (var name in names) result.CheckHostnameAndTime(name, DateTimeOffset.UtcNow);
            token.ThrowIfCancellationRequested();
            return result;
        }
        catch { result?.Dispose(); throw; }
        finally { CryptographicOperations.ZeroMemory(key); }
    }
}
