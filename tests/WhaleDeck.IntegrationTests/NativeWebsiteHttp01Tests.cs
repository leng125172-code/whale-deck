using System.Net;
using System.Security.Cryptography;
using WhaleDeck.Agent.Sites;
using WhaleDeck.Application.Sites;
using WhaleDeck.Infrastructure.Sites;

namespace WhaleDeck.IntegrationTests;

public sealed class Http01NginxFactAttribute : FactAttribute
{
    public Http01NginxFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("WHALEDECK_ISOLATED_HTTP01") != "1")
            Skip = "Requires the isolated Nginx and Pebble pair.";
    }
}

public sealed class NativeWebsiteHttp01Tests
{
    private const string Root = "/runtime";
    private static readonly string[] Names = ["alpha.whaledeck.test", "beta.whaledeck.test"];
    private static readonly Guid Site = new("11111111-1111-4111-8111-111111111111");

    // The CA accepts a real request. Only its response body is truncated after the 201 headers.
    private sealed class TruncatedOrder() : DelegatingHandler(new SocketsHttpHandler
    {
        UseProxy = false, AllowAutoRedirect = false, UseCookies = false
    })
    {
        public int Orders { get; private set; }
        private Uri? newOrder;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var response = await base.SendAsync(request, token);
            if (request.Method == HttpMethod.Get && request.RequestUri!.AbsolutePath == "/dir")
            {
                using var doc = System.Text.Json.JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(token));
                newOrder = new Uri(doc.RootElement.GetProperty("newOrder").GetString()!);
            }
            if (response.StatusCode == HttpStatusCode.Created && request.RequestUri == newOrder)
            {
                if (++Orders != 1) return response;
                Assert.NotNull(response.Headers.Location);
                response.Content.Dispose();
                response.Content = new StringContent("{", System.Text.Encoding.UTF8, "application/json");
            }
            return response;
        }
    }

    [Http01NginxFact]
    [System.Runtime.Versioning.SupportedOSPlatform("linux")]
    public async Task RealNginxRoutesOnlyTheActiveChallengeAndPebbleIssues()
    {
        if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException();
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(4));
        var token = deadline.Token;
        var web = new SiteListener("0.0.0.0", 80);
        var other = new SiteListener("0.0.0.0", 8080);
        var plan = StaticSiteRuntimePlan.Create(StaticSiteConfiguration.Create([
            new(Site, [web, other], Names, true) { AllowHttp01 = true },
            new(Guid.NewGuid(), [web], ["other.whaledeck.test"]) { AllowHttp01 = true }
        ], []));
        Assert.Equal(20000, plan.Bindings.Single(item => item.Host == web).ContainerPort);
        var index = Path.Combine(Root, "content", Site.ToString("N"), "public");
        Directory.CreateDirectory(index);
        await File.WriteAllTextAsync(Path.Combine(index, "index.html"), "site-content", token);
        StaticSitePublication.Initialize(Root, plan.TopologySha256);
        var config = """
            worker_processes 1;
            pid /tmp/nginx.pid;
            error_log /dev/stderr crit;
            events { worker_connections 128; }
            http {
              client_body_temp_path /tmp/client;
              proxy_temp_path /tmp/proxy;
              fastcgi_temp_path /tmp/fastcgi;
              uwsgi_temp_path /tmp/uwsgi;
              scgi_temp_path /tmp/scgi;
            """ + "\n" + plan.Include + "}\n";
        await File.WriteAllTextAsync(Root + "/candidate", config, token);
        File.Move(Root + "/candidate", Root + "/nginx.conf");
        using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false });
        for (var attempt = 0; ; attempt++)
        {
            try { await Fetch("/", Names[0], HttpStatusCode.OK, "site-content"); break; }
            catch (HttpRequestException) when (attempt < 50) { await Task.Delay(100, token); }
        }
        var challenge = new WebsiteAcmeChallenge(Names[0], new string('X', 43), new string('X', 43) + "." + new string('z', 43));
        var path = "/.well-known/acme-challenge/" + challenge.Token;
        var shadow = Path.Combine(index, ".well-known/acme-challenge");
        Directory.CreateDirectory(shadow);
        await File.WriteAllTextAsync(Path.Combine(shadow, challenge.Token), "not-a-challenge", token);
        await Fetch(path, Names[0], HttpStatusCode.NotFound);
        var publisher = new SiteAcmeHttpPublisher(Root, plan, Site, Authorize);
        await using (await publisher.PublishAsync(challenge, token))
        {
            await Fetch(path, Names[0], HttpStatusCode.OK, challenge.KeyAuthorization);
            await Fetch(path, Names[1], HttpStatusCode.NotFound);
            await Fetch(path, "other.whaledeck.test", HttpStatusCode.NotFound);
            await Fetch(path, "unknown.whaledeck.test", HttpStatusCode.NotFound);
            await Fetch(path, Names[0], HttpStatusCode.NotFound, port: 20001);
            await Fetch(path + "x", Names[0], HttpStatusCode.NotFound);
            await Fetch(path + "?other", Names[0], HttpStatusCode.NotFound);
            await Fetch("/.well-known/other", Names[0], HttpStatusCode.NotFound);
            await Fetch("/", Names[0], HttpStatusCode.OK, "site-content");
            await Assert.ThrowsAsync<IOException>(() => publisher.PublishAsync(challenge, token));
            await Fetch(path, Names[0], HttpStatusCode.OK, challenge.KeyAuthorization);
        }
        await Fetch(path, Names[0], HttpStatusCode.NotFound);
        using (var cancelled = CancellationTokenSource.CreateLinkedTokenSource(token))
        {
            await using var lease = await publisher.PublishAsync(challenge, cancelled.Token);
            await Fetch(path, Names[0], HttpStatusCode.OK, challenge.KeyAuthorization);
            await cancelled.CancelAsync();
            await Fetch(path, Names[0], HttpStatusCode.NotFound);
        }
        var checks = 0;
        var changed = new SiteAcmeHttpPublisher(Root, plan, Site, ct =>
            ++checks == 1 ? Authorize(ct) : throw new InvalidOperationException("publication changed"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => changed.PublishAsync(challenge, token));
        await Fetch(path, Names[0], HttpStatusCode.NotFound);
        using var account = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var acme = new WebsiteAcmeClient(new Uri("https://localhost:14000/dir"));
        var order = await acme.OrderAsync(account, Names, await acme.TermsAsync(token), Authorize, token);
        using var issued = await acme.CompleteAsync(order, account, key, Names, publisher, Authorize, token);
        Assert.Equal(Names, issued.Information.DnsNames);
        using var truncated = new TruncatedOrder();
        using var interrupted = new WebsiteAcmeClient(acme.DirectoryUrl, truncated);
        await Api.WebsiteHttpTests.VerifyHttp01Async(plan, Site, Names, interrupted, Authorize, token);
        Assert.Equal(2, truncated.Orders);
        Assert.Equal(config, await File.ReadAllTextAsync(Root + "/nginx.conf", token));
        await Fetch("/", Names[0], HttpStatusCode.OK, "site-content");
        Assert.Equal("not-a-challenge", await File.ReadAllTextAsync(Path.Combine(shadow, challenge.Token), token));

        async Task Authorize(CancellationToken ct)
        {
            if (await File.ReadAllTextAsync(Root + "/nginx.conf", ct) != config) throw new InvalidOperationException();
        }

        async Task Fetch(string target, string host, HttpStatusCode status, string? expected = null, int port = 20000)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, new Uri($"http://127.0.0.1:{port}{target}"));
            request.Headers.Host = host;
            using var response = await http.SendAsync(request, token);
            Assert.Equal(status, response.StatusCode);
            Assert.Equal(plan.Generation, response.Headers.GetValues("X-WhaleDeck-Site-Generation").Single());
            if (expected is not null) Assert.True(await response.Content.ReadAsStringAsync(token) == expected);
        }
    }
}
