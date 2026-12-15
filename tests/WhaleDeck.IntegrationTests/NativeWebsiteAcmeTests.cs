using System.Net;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using WhaleDeck.Application.Sites;
using WhaleDeck.Infrastructure.Sites;

namespace WhaleDeck.IntegrationTests;

public sealed class PebbleFactAttribute : FactAttribute
{
    public PebbleFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("WHALEDECK_ISOLATED_PEBBLE") != "1")
            Skip = "Requires the isolated Pebble test container.";
    }
}

public sealed class NativeWebsiteAcmeTests
{
    private static readonly Uri DirectoryUrl = new("https://localhost:14000/dir");
    private static readonly string[] Names = ["alpha.whaledeck.test", "beta.whaledeck.test"];

    [PebbleFact]
    public async Task RealHttpValidationInterruptionResumeAndRenewal()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var token = deadline.Token;
        using var account = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var leaf = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var publisher = new Publisher();
        var builder = WebApplication.CreateBuilder();
        builder.Configuration["AllowedHosts"] = string.Join(';', Names);
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 5002));
        await using var server = builder.Build();
        var requests = 0;
        var failures = 0;
        server.Use(async (context, next) =>
        {
            Interlocked.Increment(ref requests);
            try { await next(context); }
            finally { if (context.Response.StatusCode != 200) Interlocked.Increment(ref failures); }
        });
        server.MapGet("/.well-known/acme-challenge/{value}", (HttpContext context, string value) =>
            publisher.Resolve(context.Request.Host.Host, value));
        await server.StartAsync(token);
        WebsiteAcmeOrder order;
        string? terms;
        using (var first = new WebsiteAcmeClient(DirectoryUrl))
        {
            terms = await first.TermsAsync(token);
            Assert.NotNull(terms);
            var refused = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                first.OrderAsync(account, Names, null, Authorize, token));
            Assert.Equal("WEBSITE_ACME_TERMS_CHANGED", refused.Message);
            order = await first.OrderAsync(account, Names, terms, Authorize, token);
            var mismatch = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                first.CompleteAsync(order, account, leaf, [Names[0]], publisher, Authorize, token));
            Assert.Equal("WEBSITE_ACME_IDENTIFIER_INVALID", mismatch.Message);
            Assert.Equal(0, publisher.Published);
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                first.CompleteAsync(order, account, leaf, Names, publisher, _ =>
                {
                    if (publisher.Active) throw new UnauthorizedAccessException();
                    return Task.CompletedTask;
                }, token));
            Assert.Equal(1, publisher.Released);
            Assert.False(publisher.Active);
            Assert.Empty(publisher.Verified);
        }
        using var resumed = new WebsiteAcmeClient(DirectoryUrl);
        async Task<WebsiteCertificateMaterial> Resume()
        {
            try { return await resumed.CompleteAsync(order, account, leaf, Names, publisher, Authorize, token); }
            catch (InvalidOperationException ex) when (ex.Message.StartsWith("WEBSITE_ACME_", StringComparison.Ordinal))
            {
                throw new InvalidOperationException($"HTTP requests {requests}, failed {failures}, verified names {publisher.Verified.Length}", ex);
            }
        }
        using var issued = await Resume();
        Assert.Equal(Names, issued.Information.DnsNames);
        Assert.Equal(Names, publisher.Verified.Order(StringComparer.Ordinal));
        Assert.Equal(3, publisher.Released);
        using var replay = await resumed.CompleteAsync(order, account, leaf, Names, publisher, Authorize, token);
        Assert.Equal(issued.Information.Sha256, replay.Information.Sha256);
        Assert.Equal(3, publisher.Published);
        using var next = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var renewal = await resumed.OrderAsync(account, Names, terms, Authorize, token);
        Assert.Equal(order.Account, renewal.Account);
        Assert.NotEqual(order.Order, renewal.Order);
        using var renewed = await resumed.CompleteAsync(renewal, account, next, Names, publisher, Authorize, token);
        Assert.NotEqual(issued.Information.Sha256, renewed.Information.Sha256);
        Assert.Equal(Names, renewed.Information.DnsNames);
        Assert.Equal(publisher.Published, publisher.Released);
        Assert.False(publisher.Active);
        // A validation bypass would let this order succeed. Keep this negative control last.
        publisher.WrongContent = true;
        var negative = await resumed.OrderAsync(account, Names, terms, Authorize, token);
        var denied = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            resumed.CompleteAsync(negative, account, next, Names, publisher, Authorize, token));
        Assert.Equal("WEBSITE_ACME_CHALLENGE_UNAUTHORIZED", denied.Message);
        Assert.True(publisher.BadReplies > 0);
        Assert.Equal(publisher.Published, publisher.Released);
        Assert.False(publisher.Active);
        await server.StopAsync(token);

        static Task Authorize(CancellationToken ct) { ct.ThrowIfCancellationRequested(); return Task.CompletedTask; }
    }

    internal sealed class Publisher : IWebsiteAcmeChallenges
    {
        private volatile WebsiteAcmeChallenge? active;
        private readonly HashSet<string> verified = new(StringComparer.Ordinal);
        private int badReplies;
        internal int BadReplies => Volatile.Read(ref badReplies);
        internal bool WrongContent { get; set; }
        internal bool Active => active is not null;
        internal int Published { get; private set; }
        internal int Released { get; private set; }
        internal string[] Verified { get { lock (verified) return verified.ToArray(); } }

        internal IResult Resolve(string host, string value)
        {
            var challenge = active;
            if (challenge is null || !host.Equals(challenge.Hostname, StringComparison.OrdinalIgnoreCase) || value != challenge.Token) return Results.NotFound();
            if (WrongContent)
            {
                Interlocked.Increment(ref badReplies);
                return Results.Text("incorrect");
            }
            lock (verified) verified.Add(challenge.Hostname);
            return Results.Bytes(System.Text.Encoding.ASCII.GetBytes(challenge.KeyAuthorization), "application/octet-stream");
        }

        public Task<IAsyncDisposable> PublishAsync(WebsiteAcmeChallenge challenge, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Assert.Contains(challenge.Hostname, Names);
            Assert.Null(active);
            active = challenge;
            Published++;
            return Task.FromResult<IAsyncDisposable>(new Lease(this, challenge));
        }

        private sealed class Lease(Publisher owner, WebsiteAcmeChallenge expected) : IAsyncDisposable
        {
            public ValueTask DisposeAsync()
            {
                Assert.Same(expected, owner.active);
                owner.active = null;
                owner.Released++;
                return ValueTask.CompletedTask;
            }
        }
    }
}
