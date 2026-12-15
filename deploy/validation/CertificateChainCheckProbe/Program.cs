using System.Formats.Asn1;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using WhaleDeck.Application.Sites;

try
{
    if (args.Length == 2 && args[0] == "prepare") Prepare(args[1]);
    else if (args.Length == 3 && args[0] == "check") await Check(args[1], args[2]).ConfigureAwait(false);
    else return 2;
    return 0;
}
catch (Exception error)
{
    Console.Error.WriteLine(JsonSerializer.Serialize(new { failed = true, type = error.GetType().Name }));
    return 1;
}

static void Prepare(string directory)
{
    if (!Directory.Exists(directory) || Directory.GetFileSystemEntries(directory).Length != 0)
        throw new InvalidOperationException("FRESH_FIXTURE_DIRECTORY_REQUIRED");
    var now = DateTimeOffset.UtcNow;
    using var rootKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    var request = new CertificateRequest("CN=WhaleDeck isolated chain probe " + Guid.NewGuid().ToString("N"), rootKey, HashAlgorithmName.SHA256);
    request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
    request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
    request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, false));
    using var root = request.CreateSelfSigned(now.AddDays(-30), now.AddDays(30));
    using var leaf = Leaf(root, now.AddDays(-1), now.AddDays(1));
    using var expired = Leaf(root, now.AddDays(-2), now.AddDays(-1));
    var rootPem = root.ExportCertificatePem() + "\n";
    var leafPem = leaf.ExportCertificatePem() + "\n";
    var tampered = leaf.RawData;
    tampered[^1] ^= 1;
    File.WriteAllText(Path.Combine(directory, "roots.pem"), rootPem);
    File.WriteAllText(Path.Combine(directory, "empty-roots.pem"), "");
    File.WriteAllText(Path.Combine(directory, "chain.pem"), leafPem + rootPem);
    File.WriteAllText(Path.Combine(directory, "leaf.pem"), leafPem);
    File.WriteAllText(Path.Combine(directory, "expired.pem"), expired.ExportCertificatePem() + "\n" + rootPem);
    File.WriteAllText(Path.Combine(directory, "tampered.pem"), PemEncoding.WriteString("CERTIFICATE", tampered) + "\n" + rootPem);
    Directory.CreateDirectory(Path.Combine(directory, "empty-ca"));
    Console.WriteLine(JsonSerializer.Serialize(new { prepared = true, publicCertificatesOnly = true,
        rootSha256 = root.GetCertHashString(HashAlgorithmName.SHA256).ToLowerInvariant(),
        leafSha256 = leaf.GetCertHashString(HashAlgorithmName.SHA256).ToLowerInvariant() }));
}

static X509Certificate2 Leaf(X509Certificate2 root, DateTimeOffset notBefore, DateTimeOffset notAfter)
{
    using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    var request = new CertificateRequest("CN=chain-check.test", key, HashAlgorithmName.SHA256);
    request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
    request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
    request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new("1.3.6.1.5.5.7.3.1") }, false));
    var san = new SubjectAlternativeNameBuilder();
    san.AddDnsName("chain-check.test");
    request.CertificateExtensions.Add(san.Build());
    var aia = new AsnWriter(AsnEncodingRules.DER);
    aia.PushSequence(); aia.PushSequence();
    aia.WriteObjectIdentifier("1.3.6.1.5.5.7.48.2");
    aia.WriteCharacterString(UniversalTagNumber.IA5String, "http://127.0.0.1:9099/issuer", new Asn1Tag(TagClass.ContextSpecific, 6));
    aia.PopSequence(); aia.PopSequence();
    request.CertificateExtensions.Add(new X509Extension("1.3.6.1.5.5.7.1.1", aia.Encode(), false));
    request.CertificateExtensions.Add(CertificateRevocationListBuilder.BuildCrlDistributionPointExtension(["http://127.0.0.1:9099/crl"], false));
    return request.Create(root, notBefore, notAfter, RandomNumberGenerator.GetBytes(16));
}

static async Task Check(string directory, string name)
{
    if (name is not ("chain.pem" or "leaf.pem" or "expired.pem" or "tampered.pem"))
        throw new ArgumentException("FIXED_CERTIFICATE_CASE_REQUIRED");
    using var stop = new CancellationTokenSource();
    using var listener = new TcpListener(IPAddress.Loopback, 9099);
    listener.Start();
    var connections = 0;
    var accepting = Task.Run(async () =>
    {
        try
        {
            while (true)
            {
                using var client = await listener.AcceptTcpClientAsync(stop.Token).ConfigureAwait(false);
                Interlocked.Increment(ref connections);
                await client.GetStream().WriteAsync("HTTP/1.1 500 Probe\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"u8.ToArray(), stop.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (SocketException) when (stop.IsCancellationRequested) { }
        catch (ObjectDisposedException) when (stop.IsCancellationRequested) { }
    }, CancellationToken.None);
    WebsiteCertificateChainReport report;
    try
    {
        report = new WebsiteCertificateChainCheck(TimeProvider.System).Check(File.ReadAllText(Path.Combine(directory, name)));
        await Task.Delay(200).ConfigureAwait(false);
    }
    finally
    {
        await stop.CancelAsync().ConfigureAwait(false);
        listener.Stop();
        await accepting.ConfigureAwait(false);
    }
    Console.WriteLine(JsonSerializer.Serialize(new { report, receivedConnections = connections,
        publicCertificatesOnly = true, isolatedRootBundle = Environment.GetEnvironmentVariable("SSL_CERT_FILE") },
        new JsonSerializerOptions(JsonSerializerDefaults.Web)));
}
