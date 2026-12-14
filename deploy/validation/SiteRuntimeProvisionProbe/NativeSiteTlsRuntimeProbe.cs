using System.Net;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text.Json;
using WhaleDeck.Agent.Sites;
using WhaleDeck.Application.Sites;

[SupportedOSPlatform("linux")]
internal static class NativeSiteTlsRuntimeProbe
{
    private static readonly string[] ActiveFiles = ["current.conf", "state.json"];
    private static readonly Guid First = Guid.Parse("11111111-1111-4111-8111-111111111111");
    private static readonly Guid Second = Guid.Parse("22222222-2222-4222-8222-222222222222");
    private static readonly Guid Third = Guid.Parse("33333333-3333-4333-8333-333333333333");

    internal static async Task RunAsync(DockerStaticSiteRuntime native, StaticSiteRuntimePlan allocation, string root, string lab)
    {
        var runtime = new FaultRuntime(native); var engine = new StaticSitePublication(root, runtime);
        var http = await engine.PublishAsync(Guid.NewGuid(), new('0', 64), allocation, Allow, default);
        Require(http.Outcome == "Applied", "initial HTTP publication");
        var listeners = allocation.Bindings.Select(binding => binding.Host).ToArray();
        var tls = listeners.Where(listener => listener.Address != "127.0.0.2").ToArray();
        var clear = listeners.Single(listener => listener.Address == "127.0.0.2");
        var host = StaticSiteConfiguration.Create([
            new(First, tls, ["one.example", "alias.example"]),
            new(Second, listeners, ["127.0.0.1", "::1"], true),
            new(Third, [tls.Single(listener => listener.Address == "127.0.0.1")], ["other.example"])
        ], []);
        var routes = StaticSiteRuntimePlan.CreateAllocated(host, listeners);
        using var first = Material(0, TimeProvider.System); using var second = Material(1, TimeProvider.System); using var third = Material(2, TimeProvider.System);
        using var replacement = Material(0, TimeProvider.System); using var rollbackTarget = Material(0, TimeProvider.System); using var corruptTarget = Material(0, TimeProvider.System);
        var secret = RandomNumberGenerator.GetBytes(32);
        try
        {
            using var cipher = new WebsiteCertificateDeliveryCipher(secret);
            var initial = await Prepare([first, second, third], [1, 1, 1], TimeProvider.System);
            var applied = await engine.PublishAsync(Guid.NewGuid(), http.TargetGeneration, initial, Allow, default);
            Require(applied.Outcome == "Applied", "actual TLS publication and both namespace and host checks");
            var probes = ReadProbes(root); Require(probes.Count(probe => probe.Tls is not null) == 5 && probes.Count(probe => probe.Tls is null) == 1, "SNI and IP probes persisted with HTTP retained");
            await native.VerifyAsync(initial.Generation, probes, default);
            await native.VerifyAsync(initial.Generation, probes.Where(probe => probe.Tls?.CertificateId == Second).Select(probe => probe with { Host = "[::1]" }).ToArray(), default);
            await native.VerifyAsync(initial.Generation, probes.Where(probe => probe.Tls?.CertificateId == First).Select(probe => probe with { Host = "one.example" }).ToArray(), default);
            await Http(initial.Generation);
            var next = await Prepare([replacement, second, third], [2, 1, 1], TimeProvider.System);
            var nextReference = next.TlsReferences!.Single(reference => reference.SiteId == First).Selection;
            var wrongPeer = probes.Select(probe => probe.Tls?.CertificateId == First ? probe with
                { Tls = new(First, 2, nextReference.PublicSha256) } : probe).ToArray();
            var before = Stamp(root);
            await Reject(() => native.VerifyAsync(initial.Generation, wrongPeer, default));
            Require(before == Stamp(root), "wrong peer refusal did not write publication files");
            await Reject(() => native.VerifyAsync(new('f', 64), probes, default));
            using (var cancel = new CancellationTokenSource())
            {
                cancel.Cancel(); await Reject(() => native.VerifyAsync(initial.Generation, probes, cancel.Token));
            }
            var rotated = await engine.PublishAsync(Guid.NewGuid(), initial.Generation, next, Allow, default);
            Require(rotated.Outcome == "Applied", "actual certificate rotation");
            await native.VerifyAsync(next.Generation, ReadProbes(root), default);
            await Http(next.Generation);
            var broken = await Prepare([corruptTarget, second, third], [4, 1, 1], TimeProvider.System);
            var certificate = broken.TlsReferences!.Single(reference => reference.SiteId == First).Selection;
            var directory = Path.Combine(root, WebsiteDraftTls.RevisionDirectory(First, 4, certificate.PublicSha256)["/runtime/".Length..]);
            var keyPath = Path.Combine(directory, "privkey.pem"); var chainPath = Path.Combine(directory, "fullchain.pem");
            var originalKey = File.ReadAllBytes(keyPath); var originalChain = File.ReadAllBytes(chainPath);
            try
            {
                var otherKey = third.ExportPkcs8PrivateKey();
                try { await File.WriteAllTextAsync(keyPath, PemEncoding.WriteString("PRIVATE KEY", otherKey)); }
                finally { CryptographicOperations.ZeroMemory(otherKey); }
                var reloads = runtime.Reloads; before = Stamp(root);
                await Reject(() => engine.PublishAsync(Guid.NewGuid(), next.Generation, broken, Allow, default));
                Require(reloads == runtime.Reloads && before == Stamp(root), "mismatched private key refused before live change");
                var alternateKey = rollbackTarget.ExportPkcs8PrivateKey();
                try { await File.WriteAllTextAsync(keyPath, PemEncoding.WriteString("PRIVATE KEY", alternateKey)); }
                finally { CryptographicOperations.ZeroMemory(alternateKey); }
                await File.WriteAllTextAsync(chainPath, rollbackTarget.ExportCertificateChainPem());
                await Reject(() => engine.PublishAsync(Guid.NewGuid(), next.Generation, broken, Allow, default));
                Require(reloads == runtime.Reloads && before == Stamp(root), "matching different material refused by the approved public digest");
            }
            finally { await File.WriteAllBytesAsync(keyPath, originalKey); await File.WriteAllBytesAsync(chainPath, originalChain); CryptographicOperations.ZeroMemory(originalKey); }
            var oldClock = new At(DateTimeOffset.UtcNow.AddDays(-2));
            using (var oldFirst = Material(0, oldClock)) using (var oldSecond = Material(1, oldClock)) using (var oldThird = Material(2, oldClock))
            {
                var expired = await Prepare([oldFirst, oldSecond, oldThird], [5, 2, 2], oldClock);
                var reloads = runtime.Reloads; before = Stamp(root);
                await Reject(() => engine.PublishAsync(Guid.NewGuid(), next.Generation, expired, Allow, default));
                Require(reloads == runtime.Reloads && before == Stamp(root), "expired cached certificate refused before live change");
            }
            var target = await Prepare([rollbackTarget, second, third], [3, 1, 1], TimeProvider.System);
            runtime.WrongPeerOnce = new(First, 4, certificate.PublicSha256);
            var failedId = Guid.NewGuid();
            var restored = await engine.PublishAsync(failedId, next.Generation, target, Allow, default);
            Require(restored.Outcome == "Restored" && !File.Exists(Path.Combine(root, "pending.json")), "failed actual TLS peer check restored the previous TLS generation");
            var settled = await new StaticSitePublication(root, native).InspectOperationAsync(failedId, next.Generation, target, default);
            Require(settled.State == "Settled" && settled.Receipt?.Outcome == "Restored", "fresh component read the permanent restored TLS receipt");
            Require(ReadProbes(root).Any(probe => probe.Tls?.CertificateVersion == 2), "restored manifest retains version2 certificate");
            await native.VerifyAsync(next.Generation, ReadProbes(root), default);
            await Http(next.Generation);
            File.WriteAllText(Path.Combine(lab, "tls-runtime-scenarios.json"), JsonSerializer.Serialize(new
            {
                passed = true, actualNginxNamespaceAndIpv4Ipv6HostTlsChecks = true, actualSniAndIpCertificateChecks = true,
                persistedTlsProbes = 5, retainedHttpProbes = 1, actualUnredirectedHttpChecks = 3,
                actualCertificateRotation = true, wrongPeerAndGenerationAndCancellationRefused = true,
                keyMismatchAndPublicDigestMismatchAndExpiryRefusedBeforeReload = true,
                actualTlsProbeFailureRestoredPreviousTlsGeneration = true, freshComponentReadRestoredReceipt = true,
                noApiQueueWorkerOrAuthentikOrInstalledUiAccepted = true
            }));

            async Task<StaticSiteRuntimePlan> Prepare(WebsiteCertificateMaterial[] materials, long[] versions, TimeProvider clock)
            {
                var ids = new[] { First, Second, Third };
                var selected = StaticSiteTlsConfiguration.Create(routes, ids.Select((id, index) => new SiteTlsSelection(id, tls.Where(socket => host.Sites.Single(site => site.Id == id).Listeners.Contains(socket)).ToArray(), id, versions[index], materials[index])).ToArray(), clock.GetUtcNow());
                var plan = routes.WithTlsReferences(selected.Bindings.Select(binding => new SiteTlsReferenceBinding(binding.SiteId,
                    new(binding.Certificate.Id, binding.Certificate.Version, binding.Certificate.PublicSha256, binding.Listeners))).ToArray());
                foreach (var reference in plan.TlsReferences!)
                {
                    var now = clock.GetUtcNow(); var index = Array.IndexOf(ids, reference.SiteId); var pick = reference.Selection;
                    var binding = new WebsiteCertificateDeliveryBinding("synthetic-tls-owner", new('A', 64), Guid.NewGuid(), new('a', 64), new('b', 64),
                        "qa.site-worker", "whaledeck.files.sites", native.InstanceId, plan.TopologySha256, plan.Generation,
                        pick.CertificateId, pick.CertificateVersion, pick.PublicSha256, now, now.AddMinutes(5));
                    await new SiteTlsCertificateStore(root, binding.HostResourceId, binding.ContentRootId, native.InstanceId).StageAsync(binding,
                        cipher.Seal(binding, materials[index], clock), plan, cipher, clock, native.CheckIdentityAsync, default);
                }
                return plan;
            }
        }
        finally { CryptographicOperations.ZeroMemory(secret); }
        async Task Http(string generation)
        {
            using var client = new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(3) };
            using var request = new HttpRequestMessage(HttpMethod.Get, new UriBuilder("http", clear.Address, clear.Port).Uri);
            request.Headers.Host = "127.0.0.1";
            using var response = await client.SendAsync(request);
            Require(response.StatusCode == HttpStatusCode.OK && response.Headers.GetValues("X-WhaleDeck-Site-Generation").Single() == generation &&
                (await response.Content.ReadAsStringAsync()).Contains("synthetic-site-2", StringComparison.Ordinal), "plain HTTP still serves the default site without redirect");
        }
    }
    private static WebsiteCertificateMaterial Material(int index, TimeProvider clock) => WebsiteCertificateMaterial.CreateSelfSigned(
        index == 0 ? ["one.example", "alias.example"] : index == 1 ? ["127.0.0.1", "::1"] : ["other.example"],
        index == 0 ? WebsiteCertificateKeyAlgorithm.Rsa2048 : WebsiteCertificateKeyAlgorithm.EcdsaP256, 1, clock);
    private static SiteRuntimeProbe[] ReadProbes(string root)
    { using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "state.json"))); return document.RootElement.GetProperty("Probes").Deserialize<SiteRuntimeProbe[]>()!; }
    private static string Stamp(string root) => string.Join('|', ActiveFiles.Select(name => Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(Path.Combine(root, name))))));
    private static async Task Reject(Func<Task> action)
    {
        try { await action(); }
        catch (Exception error) when (error is InvalidOperationException or IOException or OperationCanceledException) { return; }
        throw new InvalidOperationException("Expected TLS runtime refusal.");
    }
    private static Task Allow(CancellationToken token) { token.ThrowIfCancellationRequested(); return Task.CompletedTask; }
    private static void Require(bool value, string detail) { if (!value) throw new InvalidOperationException("Actual TLS runtime proof failed: " + detail); }
    private sealed class At(DateTimeOffset now) : TimeProvider { public override DateTimeOffset GetUtcNow() => now; }
    private sealed class FaultRuntime(DockerStaticSiteRuntime runtime) : IStaticSitePublicationRuntime, IStaticSiteTlsPublicationRuntime
    {
        public string InstanceId => runtime.InstanceId;
        public string TopologySha256 => runtime.TopologySha256;
        internal int Reloads { get; private set; }
        internal SiteRuntimeTlsProbe? WrongPeerOnce { get; set; }
        public Task CheckIdentityAsync(CancellationToken token) => runtime.CheckIdentityAsync(token);
        public Task ValidateAsync(string generation, CancellationToken token) => runtime.ValidateAsync(generation, token);
        public Task ValidateTlsPlanAsync(StaticSiteRuntimePlan plan, CancellationToken token) => runtime.ValidateTlsPlanAsync(plan, token);
        public Task ReloadAsync(CancellationToken token) { Reloads++; return runtime.ReloadAsync(token); }
        public Task VerifyAsync(string generation, IReadOnlyList<SiteRuntimeProbe> probes, CancellationToken token)
        {
            if (WrongPeerOnce is not { } wrong) return runtime.VerifyAsync(generation, probes, token);
            WrongPeerOnce = null;
            return runtime.VerifyAsync(generation, probes.Select(probe => probe.Tls?.CertificateId == wrong.CertificateId ? probe with { Tls = wrong } : probe).ToArray(), token);
        }
    }
}
