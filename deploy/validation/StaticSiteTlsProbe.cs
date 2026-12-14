using System.Security.Cryptography;
using System.Text.Json;
using WhaleDeck.Agent.Sites;
using WhaleDeck.Application.Sites;

if (args.Length != 1 || !Directory.Exists(args[0])) throw new ArgumentException("An existing private QA directory is required.");
var root = Path.GetFullPath(args[0]);
var first = Guid.Parse("11111111-1111-4111-8111-111111111111");
var second = Guid.Parse("22222222-2222-4222-8222-222222222222");
var third = Guid.Parse("33333333-3333-4333-8333-333333333333");
SiteListener http = new("127.0.0.1", 18080), https = new("127.0.0.1", 18443), ip = new("127.0.0.1", 18444);
var runtime = StaticSiteRuntimePlan.Create(StaticSiteConfiguration.Create([
    new(first, [http, https], ["one.example", "alias.example"]),
    new(second, [https], ["other.example"]),
    new(third, [ip], ["127.0.0.1", "::1"], true)
], []));
using var rsa = WebsiteCertificateMaterial.CreateSelfSigned(["one.example", "alias.example"], WebsiteCertificateKeyAlgorithm.Rsa2048, 1, TimeProvider.System);
using var ec = WebsiteCertificateMaterial.CreateSelfSigned(["other.example"], WebsiteCertificateKeyAlgorithm.EcdsaP256, 1, TimeProvider.System);
using var ipCertificate = WebsiteCertificateMaterial.CreateSelfSigned(["127.0.0.1", "::1"], WebsiteCertificateKeyAlgorithm.EcdsaP384, 1, TimeProvider.System);
using var replacement = WebsiteCertificateMaterial.CreateSelfSigned(["one.example", "alias.example"], WebsiteCertificateKeyAlgorithm.EcdsaP256, 1, TimeProvider.System);
var selections = new[] { new SiteTlsSelection(first, [https], first, 1, rsa), new(second, [https], second, 1, ec), new(third, [ip], third, 1, ipCertificate) };
var initial = StaticSiteTlsConfiguration.Create(runtime, selections, DateTimeOffset.UtcNow);
var nextSelections = selections.Select(selection => selection.SiteId == first ? selection with { Material = replacement, CertificateVersion = 2 } : selection).ToArray();
var next = StaticSiteTlsConfiguration.Create(runtime, nextSelections, DateTimeOffset.UtcNow);
var deliverySecret = RandomNumberGenerator.GetBytes(32);
var deliveries = new List<SiteTlsCertificateReceipt>();
try
{
    using var sender = new WebsiteCertificateDeliveryCipher(deliverySecret);
    using var receiver = new WebsiteCertificateDeliveryCipher(deliverySecret);
    await Write(initial, selections, "sites.conf", sender, receiver);
    await Write(next, nextSelections, "sites-next.conf", sender, receiver);
}
finally { CryptographicOperations.ZeroMemory(deliverySecret); }
var wrongKey = initial.Bindings.Single(binding => binding.SiteId == second).Certificate.Directory + "/privkey.pem";
File.WriteAllText(Path.Combine(root, "sites-invalid-key.conf"), next.Include.Replace(
    next.Bindings.Single(binding => binding.SiteId == first).Certificate.Directory + "/privkey.pem", wrongKey, StringComparison.Ordinal));
File.WriteAllText(Path.Combine(root, "public.json"), JsonSerializer.Serialize(new
{
    initial = Snapshot(initial), next = Snapshot(next), encryptedCacheReceipts = deliveries,
    ports = new { http = runtime.Bindings.Single(binding => binding.Host == http).ContainerPort,
        https = runtime.Bindings.Single(binding => binding.Host == https).ContainerPort,
        ip = runtime.Bindings.Single(binding => binding.Host == ip).ContainerPort }
}));

async Task Write(StaticSiteTlsConfiguration plan, IReadOnlyList<SiteTlsSelection> source, string include,
    WebsiteCertificateDeliveryCipher sender, WebsiteCertificateDeliveryCipher receiver)
{
    var references = plan.Runtime.WithTlsReferences(plan.Bindings.Select(binding => new SiteTlsReferenceBinding(binding.SiteId,
        new(binding.Certificate.Id, binding.Certificate.Version, binding.Certificate.PublicSha256, binding.Listeners))).ToArray());
    if (references.Generation != plan.Generation || references.Include != plan.Include)
        throw new InvalidOperationException("Public references must reproduce the material-validated configuration exactly.");
    File.WriteAllText(Path.Combine(root, include), references.Include);
    var store = new SiteTlsCertificateStore(root, "qa-site-host", "qa-site-content", new('a', 64));
    foreach (var binding in plan.Bindings)
    {
        var now = DateTimeOffset.UtcNow;
        var expected = new WebsiteCertificateDeliveryBinding("synthetic-owner", new('A', 64), Guid.NewGuid(), new('a', 64),
            new('a', 64), "qa-site-host", "qa-site-content", new('a', 64), references.TopologySha256, references.Generation,
            binding.Certificate.Id, binding.Certificate.Version, binding.Certificate.PublicSha256, now, now.AddMinutes(5));
        var envelope = sender.Seal(expected, source.Single(selection => selection.SiteId == binding.SiteId).Material, TimeProvider.System);
        deliveries.Add(await store.StageAsync(expected, envelope, references, receiver, TimeProvider.System,
            token => { token.ThrowIfCancellationRequested(); return Task.CompletedTask; }, default));
    }
}

static object Snapshot(StaticSiteTlsConfiguration plan) => new
{
    plan.Generation,
    certificates = plan.Bindings.Select(binding => new { binding.SiteId, binding.Certificate.Id,
        binding.Certificate.Version, binding.Certificate.LeafSha256, binding.Certificate.PublicSha256, binding.Certificate.Directory }).ToArray()
};
