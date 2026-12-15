using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using WhaleDeck.Application.Sites;
using WhaleDeck.Infrastructure.Sites;

namespace WhaleDeck.IntegrationTests;

public sealed class WebsiteAcmeProtocolTests
{
    private static readonly Uri DirectoryUrl = new("https://ca.example/directory");
    private static readonly string[] Names = ["site.example"];
    private const string Terms = "https://terms.example/conditions";
    private static Task Allowed(CancellationToken token) { token.ThrowIfCancellationRequested(); return Task.CompletedTask; }

    [Theory]
    [InlineData("*.example.com")][InlineData("127.0.0.1")][InlineData("::1")][InlineData("localhost")]
    [InlineData("site.example:80")][InlineData("foo.example/path")][InlineData(" foo.example")]
    public void OnlyExplicitDnsIdentifiersAreAccepted(string name) =>
        Assert.ThrowsAny<ArgumentException>(() => WebsiteAcmeNames.Normalize([name]));

    [Fact]
    public void NormalizesInternationalNamesAndRejectsDuplicateAliases()
    {
        Assert.Equal("xn--fsqu00a.xn--0zwm56d", WebsiteAcmeNames.Normalize(["例子.测试"])[0]);
        Assert.Throws<ArgumentException>(() => WebsiteAcmeNames.Normalize(["site.example", "SITE.example."]));
        Assert.Throws<ArgumentException>(() => WebsiteAcmeNames.Normalize([]));
        Assert.Throws<ArgumentException>(() => WebsiteAcmeNames.Normalize(Enumerable.Range(0, 17).Select(i => $"a{i}.example").ToArray()));
    }

    [Theory]
    [InlineData("https://other.example/order")][InlineData("http://ca.example/order")]
    [InlineData("https://ca.example:444/order")][InlineData("https://name@ca.example/order")]
    [InlineData("https://ca.example/order#other")][InlineData("https://ca.example/a/../order")]
    public async Task ResumeRefusesOrderOutsideTheDirectoryBeforeSending(string url)
    {
        using var transport = new Exchange();
        using var client = new WebsiteAcmeClient(DirectoryUrl, transport);
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var leaf = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => client.CompleteAsync(
            new(new Uri("https://ca.example/account/1"), new Uri(url)), key, leaf, Names, null!, Allowed, default));
        Assert.Equal("WEBSITE_ACME_ENDPOINT_INVALID", error.Message);
        Assert.Equal(0, transport.Requests);
    }

    [Theory]
    [InlineData("normal", 2)][InlineData("badNonce", 3)][InlineData("exhausted", 4)]
    [InlineData("redirect", 0)][InlineData("rate", 1)][InlineData("mismatch", 2)]
    [InlineData("terms", 0)][InlineData("authority", 0)][InlineData("duplicate", 0)]
    public async Task SignedRequestsAreBoundToOneAccountUrlAndNonce(string variant, int posts)
    {
        using var account = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var exchange = new Exchange { Variant = variant, Account = account };
        using var client = new WebsiteAcmeClient(DirectoryUrl, exchange);
        Task<WebsiteAcmeOrder> Start() => client.OrderAsync(account, Names, Terms, Allowed, default);
        if (variant is "normal" or "badNonce")
        {
            var result = await Start();
            Assert.Equal("https://ca.example/order/1", result.Order.AbsoluteUri);
        }
        else
        {
            var failure = await Assert.ThrowsAsync<InvalidOperationException>(Start);
            Assert.Equal("WEBSITE_ACME_" + (variant switch
            {
                "exhausted" => "NONCE_RETRY_LIMIT",
                "redirect" => "DIRECTORY_UNAVAILABLE",
                "rate" => "RATE_LIMITED",
                "mismatch" => "IDENTIFIER_INVALID",
                "terms" => "TERMS_CHANGED",
                "authority" => "ENDPOINT_INVALID",
                _ => "RESPONSE_INVALID"
            }), failure.Message);
        }
        Assert.Equal(posts, exchange.Posts);
    }

    [Theory]
    [InlineData("pending", true)]
    [InlineData("ready", true)]
    [InlineData("invalid", false)]
    [InlineData("valid", false)]
    [InlineData("processing", false)]
    [InlineData("mismatch", false)]
    [InlineData("moved", false)]
    public async Task ReviewReadsOneSignedOrderWithoutCreatingOrFinalizing(string variant, bool accepted)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var exchange = new Exchange { Variant = variant, Account = key };
        using var client = new WebsiteAcmeClient(DirectoryUrl, exchange);
        var receipt = new WebsiteAcmeOrder(new Uri("https://ca.example/account/1"), new Uri("https://ca.example/order/1"));
        Task Review() => client.CheckReceiptAsync(receipt, key, Names, Allowed, default);
        if (accepted) await Review();
        else await Assert.ThrowsAsync<InvalidOperationException>(Review);
        Assert.Equal(1, exchange.Posts);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            client.CheckReceiptAsync(receipt with { Order = new Uri("https://other.example/order/1") }, key, Names, Allowed, default));
        Assert.Equal(1, exchange.Posts);
    }

    private sealed class Exchange : HttpMessageHandler
    {
        public int Requests { get; private set; }
        public int Posts { get; private set; }
        public string Variant { get; init; } = "";
        public ECDsa? Account { get; init; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            Assert.Equal("ca.example", request.RequestUri!.Host);
            Assert.NotEmpty(request.Headers.UserAgent);
            if (request.Method == HttpMethod.Get)
            {
                if (Variant == "redirect") return new(HttpStatusCode.Found);
                if (Variant == "duplicate") return new(HttpStatusCode.OK)
                {
                    Content = new StringContent("{\"meta\":{},\"meta\":{}}", Encoding.UTF8, "application/json")
                };
                return Response(new
                {
                    meta = new { termsOfService = Variant == "terms" ? Terms + "-new" : Terms },
                    newNonce = "https://ca.example/nonce",
                    newAccount = Variant == "authority" ? "https://other.example/new" : "https://ca.example/new",
                    newOrder = "https://ca.example/create"
                });
            }
            if (request.Method == HttpMethod.Head) return Response(new { }, HttpStatusCode.NoContent);
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal("application/jose+json", request.Content!.Headers.ContentType!.MediaType);
            using var message = JsonDocument.Parse(await request.Content.ReadAsStringAsync(cancellationToken));
            var encoded = message.RootElement.GetProperty("protected").GetString()!;
            var payload = message.RootElement.GetProperty("payload").GetString()!;
            var signature = Decode(message.RootElement.GetProperty("signature").GetString()!);
            Assert.True(Account!.VerifyData(Encoding.ASCII.GetBytes(encoded + "." + payload), signature,
                HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
            using var header = JsonDocument.Parse(Decode(encoded));
            Assert.Equal(request.RequestUri.AbsoluteUri, header.RootElement.GetProperty("url").GetString());
            Assert.Equal("nonce_" + Posts, header.RootElement.GetProperty("nonce").GetString());
            var registration = request.RequestUri.AbsolutePath == "/new";
            Assert.Equal(registration, header.RootElement.TryGetProperty("jwk", out _));
            Assert.NotEqual(registration, header.RootElement.TryGetProperty("kid", out _));
            Posts++;
            if (request.RequestUri.AbsolutePath == "/order/1")
            {
                Assert.Empty(payload);
                Assert.Equal("https://ca.example/account/1", header.RootElement.GetProperty("kid").GetString());
                return Response(new
                {
                    status = Variant is "moved" or "mismatch" ? "pending" : Variant,
                    identifiers = new[] { new { type = "dns", value = Variant == "mismatch" ? "other.example" : Names[0] } }
                }, HttpStatusCode.OK, Variant == "moved" ? "different" : null);
            }
            if (Variant == "rate") return Response(new { }, HttpStatusCode.TooManyRequests);
            if (Variant == "exhausted" || Variant == "badNonce" && Posts == 1)
                return Response(new { type = "urn:ietf:params:acme:error:badNonce" }, HttpStatusCode.BadRequest);
            if (registration) return Response(new { status = "valid" }, HttpStatusCode.OK, "account");
            return Response(new { identifiers = new[] { new { type = "dns", value = Variant == "mismatch" ? "else.example" : Names[0] } } },
                HttpStatusCode.Created, "order");
        }

        private HttpResponseMessage Response(object value, HttpStatusCode code = HttpStatusCode.OK, string? location = null)
        {
            var response = new HttpResponseMessage(code) { Content = JsonContent.Create(value) };
            response.Headers.Add("Replay-Nonce", "nonce_" + Posts);
            if (location is not null) response.Headers.Location = new Uri($"https://ca.example/{location}/1");
            return response;
        }

        private static byte[] Decode(string text) =>
            Convert.FromBase64String(text.Replace('-', '+').Replace('_', '/').PadRight((text.Length + 3) / 4 * 4, '='));
    }
}
