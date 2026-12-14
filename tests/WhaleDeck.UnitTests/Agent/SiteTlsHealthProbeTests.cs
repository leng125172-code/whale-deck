using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Runtime.Versioning;
using System.Runtime.CompilerServices;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using WhaleDeck.Agent.Sites;
using WhaleDeck.Application.Sites;

namespace WhaleDeck.UnitTests.Agent;

[SupportedOSPlatform("linux")]
public sealed class SiteTlsHealthProbeTests
{
    private static readonly string Generation = new('a', 64);

    [Fact]
    public void HttpManifestShapeRemainsIdenticalAndTlsReferencesFollowEachSocket()
    {
        Assert.Equal("{\"Port\":20000,\"Host\":\"one.example\"}", JsonSerializer.Serialize(new SiteRuntimeProbe(20000, "one.example")));
        Assert.Null(JsonSerializer.Deserialize<SiteRuntimeProbe>("{\"Port\":20000,\"Host\":\"one.example\"}")!.Tls);
        var id = Guid.NewGuid(); var http = new SiteListener("127.0.0.1", 18080); var https = new SiteListener("127.0.0.1", 18443);
        var plan = StaticSiteRuntimePlan.Create(StaticSiteConfiguration.Create([new(id, [http, https], ["one.example"])], []));
        var selected = plan.WithTlsReferences([new(id, new(Guid.NewGuid(), 1, new('b', 64), [https]))]);
        var probes = StaticSitePublication.Probes(selected); Assert.Equal(2, probes.Length);
        Assert.Null(probes.Single(probe => probe.Port == plan.Bindings.Single(binding => binding.Host == http).ContainerPort).Tls);
        Assert.NotNull(probes.Single(probe => probe.Port == plan.Bindings.Single(binding => binding.Host == https).ContainerPort).Tls);
        Assert.False(SiteTlsHealthProbe.ValidProbe(probes[0] with { Host = "one.example\r\nX: bad" }));
        Assert.False(SiteTlsHealthProbe.ValidProbe(probes[0] with { Tls = new(Guid.Empty, 1, new('b', 64)) }));
    }

    [Fact]
    public async Task PinnedSelfSignedPeerAndExpectedGenerationAreAccepted()
    {
        using var material = Certificate("one.example"); using var expected = material.CreateTlsCertificate();
        await Exchange(expected, expected, "one.example", Header(Generation), TimeProvider.System);
    }

    [Theory]
    [InlineData("pin")]
    [InlineData("name")]
    [InlineData("time")]
    [InlineData("generation")]
    [InlineData("duplicate")]
    [InlineData("headers")]
    [InlineData("status")]
    public async Task PeerOrResponseMismatchCannotSatisfyReadiness(string fault)
    {
        using var first = Certificate("one.example"); using var second = Certificate("one.example");
        using var actual = first.CreateTlsCertificate(); using var replacement = second.CreateTlsCertificate();
        var expected = fault == "pin" ? replacement : actual;
        var host = fault == "name" ? "other.example" : "one.example";
        var response = fault switch
        {
            "generation" => Header(new('b', 64)),
            "status" => Header(Generation).Replace("HTTP/1.1", "HTTP/1.9", StringComparison.Ordinal),
            "duplicate" => "HTTP/1.1 200 OK\r\nX-WhaleDeck-Site-Generation: " + Generation + "\r\nX-WhaleDeck-Site-Generation: " + Generation + "\r\n\r\n",
            "headers" => "HTTP/1.1 200 OK\r\nX-Long: " + new string('x', 17000) + "\r\n\r\n",
            _ => Header(Generation)
        };
        var clock = fault == "time" ? new At(DateTimeOffset.UtcNow.AddDays(2)) : TimeProvider.System;
        await Assert.ThrowsAsync<InvalidOperationException>(() => Exchange(actual, expected, host, response, clock));
    }

    [Fact]
    public async Task CancellationClosesAnUnresponsivePeer()
    {
        using var material = Certificate("one.example"); using var expected = material.CreateTlsCertificate();
        using var listener = new TcpListener(IPAddress.Loopback, 0); listener.Start();
        using var client = new TcpClient(); await client.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port);
        using var server = await listener.AcceptTcpClientAsync();
        using var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => SiteTlsHealthProbe.VerifyAsync(client.GetStream(), expected,
            "one.example", Generation, TimeProvider.System, cancel.Token));
    }

    [Fact]
    public void CachedKeyAndPublicRevisionAndValidityAreCheckedWithoutExportingAKey()
    {
        var root = Directory.CreateDirectory(Path.Combine(SourceDirectory(), "wd-tls-read-" + Guid.NewGuid().ToString("N")), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        using var first = Certificate("one.example"); using var other = Certificate("one.example");
        var id = Guid.NewGuid(); var digest = WebsiteDraftWrite.Hash(first.ExportCertificateChainPem() + "\n" + JsonSerializer.Serialize(first.Information));
        try
        {
            var files = new SitePublicationFiles(root.FullName);
            var path = WebsiteDraftTls.RevisionDirectory(id, 1, digest)["/runtime/".Length..];
            Directory.CreateDirectory(Path.Combine(root.FullName, path));
            var directory = new DirectoryInfo(Path.Combine(root.FullName, path));
            for (var current = directory; current.FullName != root.FullName; current = current.Parent!)
                File.SetUnixFileMode(current.FullName, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            files.Write(path + "/fullchain.pem", first.ExportCertificateChainPem());
            WriteKey(first);
            using var peer = files.ReadTlsPeer(new(id, 1, digest), "one.example", TimeProvider.System);
            Assert.False(peer.HasPrivateKey); Assert.Equal(first.Information.Sha256, peer.GetCertHashString(HashAlgorithmName.SHA256).ToLowerInvariant());
            Assert.Throws<InvalidOperationException>(() => files.ReadTlsPeer(new(id, 1, digest), "wrong.example", TimeProvider.System));
            Assert.Throws<InvalidOperationException>(() => files.ReadTlsPeer(new(id, 1, digest), "one.example", new At(DateTimeOffset.UtcNow.AddDays(2))));
            WriteKey(other);
            Assert.Throws<InvalidOperationException>(() => files.ReadTlsPeer(new(id, 1, digest), "one.example", TimeProvider.System));
            void WriteKey(WebsiteCertificateMaterial material)
            {
                var key = material.ExportPkcs8PrivateKey();
                try { files.Write(path + "/privkey.pem", PemEncoding.WriteString("PRIVATE KEY", key)); }
                finally { CryptographicOperations.ZeroMemory(key); }
            }
        }
        finally { root.Delete(recursive: true); }
    }

    private static async Task Exchange(X509Certificate2 actual, X509Certificate2 expected, string host, string response, TimeProvider clock)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var listener = new TcpListener(IPAddress.Loopback, 0); listener.Start();
        var serve = Serve();
        using var client = new TcpClient();
        try
        {
            await client.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port, deadline.Token);
            await SiteTlsHealthProbe.VerifyAsync(client.GetStream(), expected, host, Generation, clock, deadline.Token);
        }
        finally { client.Close(); await serve; }
        async Task Serve()
        {
            using var connection = await listener.AcceptTcpClientAsync(deadline.Token); using var tls = new SslStream(connection.GetStream());
            try
            {
                await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = actual,
                    EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13 }, deadline.Token);
                var request = new byte[4096]; _ = await tls.ReadAsync(request, deadline.Token);
                await tls.WriteAsync(Encoding.ASCII.GetBytes(response), deadline.Token); await tls.FlushAsync(deadline.Token);
            }
            catch (Exception error) when (error is IOException or AuthenticationException) { }
        }
    }
    private static string Header(string generation) => "HTTP/1.1 200 OK\r\nX-WhaleDeck-Site-Generation: " + generation + "\r\nConnection: close\r\n\r\n";
    private static WebsiteCertificateMaterial Certificate(string host) => WebsiteCertificateMaterial.CreateSelfSigned([host], WebsiteCertificateKeyAlgorithm.EcdsaP256, 1, TimeProvider.System);
    private static string SourceDirectory([CallerFilePath] string file = "") => Path.GetDirectoryName(file)!;
    private sealed class At(DateTimeOffset now) : TimeProvider { public override DateTimeOffset GetUtcNow() => now; }
}
