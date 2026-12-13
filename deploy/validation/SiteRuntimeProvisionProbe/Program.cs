using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using WhaleDeck.Agent.Services;
using WhaleDeck.Agent.Sites;
using WhaleDeck.Application.Sites;

if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException();
await ProvisionProbe.RunAsync(args);

[SupportedOSPlatform("linux")]
internal static class ProvisionProbe
{
    private static readonly Guid First = Guid.Parse("11111111-1111-4111-8111-111111111111");
    private static readonly Guid Second = Guid.Parse("22222222-2222-4222-8222-222222222222");
    private static readonly Guid Third = Guid.Parse("33333333-3333-4333-8333-333333333333");
    private static readonly string Bootstrap = new('0', 64);
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    internal static async Task RunAsync(string[] args)
    {
        var mode = args[0]; var lab = args[1]; var image = args[2]; var user = args[3];
        var port = int.Parse(args[4], CultureInfo.InvariantCulture); var operation = Guid.Parse(args[5]);
        var registry = new ResourceRegistry(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        { ["Agent:ResourceRegistryFile"] = Path.Combine(lab, "resources.json"), ["Agent:RequireResourceRegistry"] = "true" }).Build());
        var runner = new BoundedProcessRunner();
        SiteRuntimeProvisioning Manager(string id) => new(runner, registry, "qa.site-" + id, image, user);
        string Root(string id) => registry.Require("qa.site-" + id, "site-publish").Path!;
        if (mode is "hold" or "recover")
        {
            var manager = Manager("crash"); var plan = Plan(port, "one.example");
            var crashReceipt = await manager.CreateAsync(operation, plan, [], Allow, default);
            Require(crashReceipt.Outcome == "Ready", "crash fixture ready");
            var observed = await manager.ObserveAsync(plan, default);
            Require(observed.Outcome == "Ready" && !observed.HasUnresolvedIntent, "crash fixture observed");
            File.WriteAllText(Path.Combine(lab, mode == "hold" ? "hold-ready.json" : "recovered.json"), JsonSerializer.Serialize(new { receipt = crashReceipt, observed }, JsonOptions));
            if (mode == "hold") await Task.Delay(Timeout.InfiniteTimeSpan);
            return;
        }
        var requests = new List<object>(); var refusals = new List<string>(); var receipts = new List<SiteRuntimeProvisionReceipt>();
        var main = Manager("main"); var allocation = Plan(port, "one.example");
        var guard = Manager("guard");
        await Refuse("protected-port", () => guard.CreateAsync(Guid.NewGuid(), allocation, [new("::", port)], Allow, default));
        using (var occupied = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp))
        {
            occupied.Bind(new IPEndPoint(IPAddress.Loopback, port)); occupied.Listen(1);
            await Refuse("live-host-socket", () => guard.CreateAsync(Guid.NewGuid(), allocation, [], Allow, default));
        }
        var calls = 0;
        await Refuse("late-authorization", () => guard.CreateAsync(Guid.NewGuid(), allocation, [],
            _ => ++calls == 2 ? throw new UnauthorizedAccessException() : Task.CompletedTask, default));
        Require(!File.Exists(Path.Combine(Root("guard"), "runtime-intent.json")), "guard rejected before intent");

        var receipt = await main.CreateAsync(operation, allocation, [], Allow, default);
        Require(receipt.Outcome == "Ready" && receipt.ContainerId is not null && receipt.NetworkId is not null, "main owned creation"); receipts.Add(receipt);
        var root = Root("main");
        foreach (var (site, body) in new[] { (First, "synthetic-site-one\n"), (Second, "synthetic-site-two\n"), (Third, "synthetic-site-three\n") })
        {
            var content = Path.Combine(root, "content", site.ToString("N"), "public"); Directory.CreateDirectory(content);
            File.WriteAllText(Path.Combine(content, "index.html"), body); File.WriteAllText(Path.Combine(content, ".env"), "synthetic-hidden-marker\n");
        }
        var runtime = main.Bind(receipt, allocation);
        var publication = new StaticSitePublication(root, runtime);
        var published = await publication.PublishAsync(Guid.NewGuid(), Bootstrap, allocation, Allow, default);
        File.WriteAllText(Path.Combine(lab, "first-publication.json"), JsonSerializer.Serialize(published, JsonOptions));
        Require(published.Outcome == "Applied", "published over actual host ports");
        await Http("ipv4-named", "127.0.0.1", "one.example", 200, "synthetic-site-one\n", allocation.Generation);
        await Http("ipv4-alias", "127.0.0.1", "alias.example", 200, "synthetic-site-one\n", allocation.Generation);
        await Http("shared-host-port", "127.0.0.1", "other.example", 200, "synthetic-site-three\n", allocation.Generation);
        await Http("unknown-host", "127.0.0.1", "unknown.example", 404, null, allocation.Generation);
        await Http("distinct-ip-same-port-default", "127.0.0.2", "127.0.0.2", 200, "synthetic-site-two\n", allocation.Generation);
        await Http("ipv6-published-to-ipv4-bridge", "::1", "one.example", 200, "synthetic-site-one\n", allocation.Generation);
        await Http("hidden-and-private-headers", "127.0.0.1", "one.example", 404, null, allocation.Generation, "/.env?syntheticPrivate=query-marker");
        var stable = Hashes(root);
        Require(await main.CreateAsync(operation, allocation, [], Allow, default) == receipt, "exact replay");
        Require(stable == Hashes(root), "replay bytes unchanged");
        await Refuse("different-operation", () => main.CreateAsync(Guid.NewGuid(), allocation, [], Allow, default));
        await Refuse("different-topology", () => main.CreateAsync(operation, Plan(port + 1, "one.example"), [], Allow, default));
        var second = Plan(port, "updated.example", allocation);
        Require((await publication.PublishAsync(Guid.NewGuid(), allocation.Generation, second, Allow, default)).Outcome == "Applied", "host update");
        await Http("updated-host", "127.0.0.1", "updated.example", 200, "synthetic-site-one\n", second.Generation);
        await Http("removed-host", "127.0.0.1", "one.example", 404, null, second.Generation);
        var before = await Inspect(receipt.ContainerId!);
        await runner.RunAsync("/usr/bin/docker", ["stop", "--time", "5", receipt.ContainerId!], null, TimeSpan.FromSeconds(15), "QA_STOP", default);
        await runner.RunAsync("/usr/bin/docker", ["start", receipt.ContainerId!], null, TimeSpan.FromSeconds(15), "QA_START", default);
        var after = await Inspect(receipt.ContainerId!);
        Require(before != after, "actual container PID and start changed");
        File.WriteAllText(Path.Combine(lab, "main-process-restart.json"), JsonSerializer.Serialize(new { before, after }, JsonOptions));
        Require((await Manager("main").ObserveAsync(allocation, default)).Outcome == "Ready", "reconstructed lifecycle observes exact runtime");
        Require(await main.CreateAsync(operation, allocation, [], Allow, default) == receipt, "replay after actual restart");
        var current = await publication.ObserveAsync(default);
        Require(current.RuntimeMatch == "Current" && current.CurrentGeneration == second.Generation, "published generation survived");
        await Http("same-port-after-restart", "127.0.0.1", "updated.example", 200, "synthetic-site-one\n", second.Generation);

        var broken = Manager("collision"); var collisionPlan = Plan(port + 1, "collision.example"); var collisionCalls = 0;
        using (var collision = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp))
        {
            var failed = await broken.CreateAsync(Guid.NewGuid(), collisionPlan, [], _ =>
            {
                if (++collisionCalls == 2) { collision.Bind(new IPEndPoint(IPAddress.Loopback, port + 1)); collision.Listen(1); }
                return Task.CompletedTask;
            }, default);
            Require(failed.Outcome == "Unknown" && failed.NetworkId is not null && failed.ContainerId is not null, "real Docker bind failure is unknown"); receipts.Add(failed);
        }
        var collisionBefore = Hashes(Root("collision"));
        Require((await broken.ObserveAsync(collisionPlan, default)).HasUnresolvedIntent, "collision pending");
        await Refuse("partial-creation-same-operation", () => broken.CreateAsync(receipts[1].OperationId, collisionPlan, [], Allow, default));
        await Refuse("partial-creation-new-operation", () => broken.CreateAsync(Guid.NewGuid(), collisionPlan, [], Allow, default));
        Require(collisionBefore == Hashes(Root("collision")), "partial refusal and observation read-only");

        var revoked = Manager("revoked"); var revokeCalls = 0;
        var denied = await revoked.CreateAsync(Guid.NewGuid(), Plan(port + 2, "revoked.example"), [],
            _ => ++revokeCalls == 3 ? throw new UnauthorizedAccessException() : Task.CompletedTask, default);
        Require(denied.Outcome == "Unknown" && denied.NetworkId is not null && denied.ContainerId is null, "late revoke stops before container creation"); receipts.Add(denied);
        var revokeBefore = Hashes(Root("revoked"));
        Require((await revoked.ObserveAsync(Plan(port + 2, "revoked.example"), default)).HasUnresolvedIntent, "revoked pending");
        Require(revokeBefore == Hashes(Root("revoked")), "revoked observation read-only");
        File.WriteAllText(Path.Combine(lab, "scenarios.json"), JsonSerializer.Serialize(new { receipts, requests, refusals,
            exactReplayPreservedBytes = true, actualProcessRestartSameContainer = true,
            actualDockerBindFailureUnknownFenced = true, actualAuthorizationAfterNetworkStopsContainerCreation = true,
            notInstalledAgentService = true, notPublicWebsiteCenter = true }, JsonOptions));
        Console.WriteLine("SITE_RUNTIME_PROVISION_NATIVE_SCENARIOS_PASSED");

        async Task Refuse(string name, Func<Task> action)
        {
            try { await action(); }
            catch (Exception error) when (error is InvalidOperationException or UnauthorizedAccessException)
            {
                var expected = name switch
                {
                    "protected-port" or "live-host-socket" => "SITE_RUNTIME_HOST_BINDING_UNAVAILABLE",
                    "different-operation" or "different-topology" => "SITE_RUNTIME_REPLAY_MISMATCH",
                    "partial-creation-same-operation" or "partial-creation-new-operation" => "SITE_RUNTIME_UNRESOLVED",
                    _ => ""
                };
                if (name == "late-authorization" ? error is not UnauthorizedAccessException : error.Message != expected)
                    throw new InvalidOperationException("Wrong refusal cause: " + name, error);
                refusals.Add(name); return;
            }
            throw new InvalidOperationException("Expected refusal: " + name);
        }
        async Task<string> Inspect(string cid)
        {
            var result = await runner.RunAsync("/usr/bin/docker", ["inspect", "--format", "{{.State.Pid}}|{{.State.StartedAt}}", cid], null, TimeSpan.FromSeconds(10), "QA_INSPECT", default);
            return result.StandardOutput;
        }
        async Task Http(string name, string address, string host, int status, string? body, string generation, string path = "/")
        {
            using var handler = new SocketsHttpHandler { UseProxy = false, UseCookies = false, AllowAutoRedirect = false };
            using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(5) };
            var uri = new UriBuilder(Uri.UriSchemeHttp, address, port);
            var parts = path.Split('?', 2); uri.Path = parts[0]; if (parts.Length == 2) uri.Query = parts[1];
            using var request = new HttpRequestMessage(HttpMethod.Get, uri.Uri);
            request.Headers.Host = host; request.Headers.Add("Cookie", "syntheticPrivate=cookie-marker"); request.Headers.Add("Authorization", "Bearer synthetic-authorization-marker");
            using var response = await client.SendAsync(request);
            var content = await response.Content.ReadAsStringAsync();
            Require((int)response.StatusCode == status && response.Headers.GetValues("X-WhaleDeck-Site-Generation").Single() == generation &&
                (body is null || content == body) && !content.Contains("synthetic-hidden-marker", StringComparison.Ordinal), name);
            requests.Add(new { name, address, port, status, generation, contentSha256 = Hash(content) });
        }
    }

    private static StaticSiteRuntimePlan Plan(int port, string name, StaticSiteRuntimePlan? allocated = null) => StaticSiteRuntimePlan.Create(StaticSiteConfiguration.Create([
        new(First, [new("127.0.0.1", port), new("::1", port)], [name, "alias.example"]),
        new(Second, [new("127.0.0.2", port)], [], true),
        new(Third, [new("127.0.0.1", port)], ["other.example"])
    ], []), allocated);
    private static Task Allow(CancellationToken token) { token.ThrowIfCancellationRequested(); return Task.CompletedTask; }
    private static void Require(bool value, string name) { if (!value) throw new InvalidOperationException("Native runtime check failed: " + name); }
    private static string Hash(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    private static string Hashes(string root) => string.Join('|', Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
        .Order(StringComparer.Ordinal).Select(path => Path.GetRelativePath(root, path) + ":" + Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path)))));
}
