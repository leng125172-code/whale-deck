using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using WhaleDeck.Application.Sites;

if (args.Length != 1 || !Directory.Exists(args[0])) throw new ArgumentException("EXISTING_OWNED_CRL_FIXTURE_DIRECTORY_REQUIRED");
var directory = Path.GetFullPath(args[0]);
if (Directory.EnumerateFileSystemEntries(directory).Any()) throw new ArgumentException("EMPTY_CRL_FIXTURE_DIRECTORY_REQUIRED");
var now = DateTimeOffset.UtcNow;
var checker = new WebsiteCertificateCrlCheck(TimeProvider.System);
var reports = new List<object>();
foreach (var rsa in new[] { false, true })
{
    using var issuer = Root(rsa, now); using var other = Root(rsa, now);
    using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    var request = new CertificateRequest("CN=crl-native.test", key, HashAlgorithmName.SHA256);
    request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
    request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
    request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new("1.3.6.1.5.5.7.3.1") }, false));
    using var rsaKey = issuer.GetRSAPrivateKey(); using var ecKey = issuer.GetECDsaPrivateKey();
    var generator = rsa ? X509SignatureGenerator.CreateForRSA(rsaKey!, RSASignaturePadding.Pkcs1) : X509SignatureGenerator.CreateForECDsa(ecKey!);
    using var leaf = request.Create(issuer.SubjectName, generator, now.AddDays(-1), now.AddDays(30), new byte[] { 0x80, 0x00, 0x11 });
    var prefix = rsa ? "rsa" : "ecdsa";
    File.WriteAllText(Path.Combine(directory, prefix + "-issuer.pem"), issuer.ExportCertificatePem());
    File.WriteAllText(Path.Combine(directory, prefix + "-leaf.pem"), leaf.ExportCertificatePem());
    foreach (var name in new[] { "not-listed", "revoked", "bad-signature", "expired", "wrong-key", "bad-certificate" })
    {
        var builder = new CertificateRevocationListBuilder();
        if (name == "revoked") builder.AddEntry(leaf, now.AddHours(-2), X509RevocationReason.KeyCompromise);
        var crl = builder.Build(name == "wrong-key" ? other : issuer, 1,
            name == "expired" ? now.AddHours(-1) : now.AddHours(1), HashAlgorithmName.SHA256,
            rsa ? RSASignaturePadding.Pkcs1 : null, name == "expired" ? now.AddDays(-1) : now.AddHours(-1));
        if (name == "bad-signature") crl[^1] ^= 1;
        var leafDer = leaf.RawData;
        if (name == "bad-certificate") leafDer[^1] ^= 1;
        using var publicLeaf = X509CertificateLoader.LoadCertificate(leafDer);
        using var publicIssuer = X509CertificateLoader.LoadCertificate(issuer.RawData);
        var report = checker.Check(crl, publicLeaf, publicIssuer);
        var expected = name switch { "not-listed" => "NotListed", "revoked" => "Revoked", _ => "Unknown" };
        if (report.Status != expected) throw new InvalidOperationException("CRL_NATIVE_RESULT_MISMATCH_" + prefix + "_" + name);
        var caseName = prefix + "-" + name;
        File.WriteAllBytes(Path.Combine(directory, caseName + ".crl"), crl);
        File.WriteAllText(Path.Combine(directory, caseName + ".pem"), publicLeaf.ExportCertificatePem());
        reports.Add(new { name = caseName, expected, report, issuer = prefix + "-issuer.pem", certificate = caseName + ".pem", crl = caseName + ".crl" });
    }
}
await PathProbe.RunAsync(directory);
Console.WriteLine(JsonSerializer.Serialize(new { pathCases = 6, cases = reports, publicFilesOnly = true, privateKeysPersisted = false,
    networkChecksPerformed = false, trustStoreChanged = false }, new JsonSerializerOptions(JsonSerializerDefaults.Web)));

static X509Certificate2 Root(bool rsa, DateTimeOffset now)
{
    using var rsaKey = rsa ? RSA.Create(2048) : null; using var ecKey = rsa ? null : ECDsa.Create(ECCurve.NamedCurves.nistP256);
    var request = rsa ? new CertificateRequest("CN=CRL native issuer", rsaKey!, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1) :
        new CertificateRequest("CN=CRL native issuer", ecKey!, HashAlgorithmName.SHA256);
    request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
    request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
    request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, false));
    return request.CreateSelfSigned(now.AddDays(-2), now.AddDays(90));
}
