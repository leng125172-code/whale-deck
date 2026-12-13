using System.Globalization;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using WhaleDeck.Agent.Services;
using WhaleDeck.Agent.Sites;
using WhaleDeck.Application.Sites;

if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException();
await Probe.RunAsync(args);

[SupportedOSPlatform("linux")]
internal static class Probe
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private static readonly string Bootstrap = new('0', 64);
    private static readonly Guid First = Guid.Parse("11111111-1111-4111-8111-111111111111");
    private static readonly Guid Second = Guid.Parse("22222222-2222-4222-8222-222222222222");
    private static readonly Guid Third = Guid.Parse("33333333-3333-4333-8333-333333333333");
    private static readonly IReadOnlySet<int> ExitZeroOrOne = new HashSet<int> { 0, 1 };

    internal static async Task RunAsync(string[] args)
    {
        var root = args[1];
        var first = Plan("one.example");
        if (args[0] == "initialize")
        {
            StaticSitePublication.Initialize(root, first.TopologySha256);
            Console.WriteLine(JsonSerializer.Serialize(new { topology = first.TopologySha256, generation = first.Generation }));
            return;
        }
        var cid = args[2];
        var image = args[3];
        var registry = new ResourceRegistry(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Agent:ResourceRegistryFile"] = args[4], ["Agent:RequireResourceRegistry"] = "true"
        }).Build());
        var runner = new BoundedProcessRunner();
        var native = new DockerStaticSiteRuntime(runner, registry, "qa.site-host", cid, image, first.TopologySha256,
            Environment.GetEnvironmentVariable("WHALEDECK_QA_SITE_USER") ?? throw new InvalidOperationException());
        var fault = new FaultRuntime(native, runner, root);
        var engine = new StaticSitePublication(root, fault);
        var receipts = new List<SitePublicationReceipt>();
        var requests = new List<object>();
        var refusals = new List<string>();
        if (args[0] is "crash-publication" or "recover-publication" or "replay-recovery")
        {
            var crashOperation = Guid.ParseExact(args[6], "D"); var previous = args[7];
            var crashPlan = Plan("crash.example", first);
            await native.CheckIdentityAsync(default);
            if (args[0] == "crash-publication")
            {
                fault.HoldNextReloadMarker = args[5];
                await engine.PublishAsync(crashOperation, previous, crashPlan, Allow, default);
                throw new InvalidOperationException("QA publication helper should have been killed while held.");
            }
            var inspected = await engine.InspectOperationAsync(crashOperation, previous, crashPlan, default);
            Require(args[0] == "recover-publication" ? inspected.State == "Pending" && inspected.RuntimeMatch == "Target" :
                inspected.State == "Settled" && inspected.Receipt?.Outcome == "Applied", "fresh helper operation observation");
            var confirmed = await engine.ConfirmObservedAsync(crashOperation, previous, crashPlan, "Applied", Allow, default);
            var snapshot = StateHashes(root);
            Require(confirmed == await engine.PublishAsync(crashOperation, previous, crashPlan, Allow, default), "delayed original apply is receipt-only");
            Require(confirmed == await engine.ConfirmObservedAsync(crashOperation, previous, crashPlan, "Applied", Allow, default), "recovery replay");
            Require(confirmed == await engine.DiscardUnstartedAsync(crashOperation, previous, crashPlan, Allow, default), "never discard applied receipt");
            await Http("crash-recovered-target", 20000, "crash.example", 200, "synthetic-site-1\n", crashPlan.Generation);
            Require(fault.Reloads == 0 && snapshot == StateHashes(root), "fresh helper recovery does not reload or rewrite receipt");
            File.WriteAllText(args[5], JsonSerializer.Serialize(new { inspected, confirmed, requests, reloadCalls = fault.Reloads,
                rootBeforeReplaySha256 = Hash(snapshot), rootAfterReplaySha256 = Hash(StateHashes(root)),
                nativeConfigurationSha256 = Hash(File.ReadAllText(Path.Combine(root, "current.conf"))) }, JsonOptions));
            return;
        }
        await native.CheckIdentityAsync(default);
        var wrongImage = new DockerStaticSiteRuntime(runner, registry, "qa.site-host", cid, "sha256:" + new string('f', 64), first.TopologySha256,
            Environment.GetEnvironmentVariable("WHALEDECK_QA_SITE_USER")!);
        await Refuse("image-identity", () => wrongImage.CheckIdentityAsync(default));

        var badGeneration = new string('d', 64);
        var badRoot = Path.Combine(root, "generations", badGeneration);
        Directory.CreateDirectory(badRoot, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        File.WriteAllText(Path.Combine(badRoot, "nginx.conf"), "not_a_valid_directive;\n");
        File.SetUnixFileMode(Path.Combine(badRoot, "nginx.conf"), UnixFileMode.UserRead | UnixFileMode.UserWrite);
        await Refuse("native-nginx-preflight", () => native.ValidateAsync(badGeneration, default));
        Require(!File.Exists(Path.Combine(root, "pending.json")), "preflight intent");

        var operation = Guid.NewGuid();
        var applied = await engine.PublishAsync(operation, Bootstrap, first, Allow, default);
        Require(applied.Outcome == "Applied", "first application"); receipts.Add(applied);
        await Http("named", 20000, "one.example", 200, "synthetic-site-1\n", first.Generation);
        await Http("alias", 20000, "alias.example", 200, "synthetic-site-1\n", first.Generation);
        await Http("shared-listener", 20000, "other.example", 200, "synthetic-site-3\n", first.Generation);
        await Http("unknown-host", 20000, "unknown.example", 404, null, first.Generation);
        await Http("explicit-default", 20001, "127.0.0.1", 200, "synthetic-site-2\n", first.Generation);
        await Http("privacy", 20000, "one.example", 404, null, first.Generation, "/.env?syntheticPrivate=query-marker");
        var reloads = fault.Reloads;
        Require(await engine.PublishAsync(operation, Bootstrap, first, Allow, default) == applied && fault.Reloads == reloads, "same operation replay");
        await Refuse("stale-generation", () => engine.PublishAsync(Guid.NewGuid(), Bootstrap, first, Allow, default));
        await Refuse("authorization", () => engine.PublishAsync(Guid.NewGuid(), first.Generation, first,
            _ => throw new UnauthorizedAccessException(), default));

        var second = Plan("updated.example", first);
        var updated = await engine.PublishAsync(Guid.NewGuid(), first.Generation, second, Allow, default);
        Require(updated.Outcome == "Applied", "updated application"); receipts.Add(updated);
        await Http("updated-name", 20000, "updated.example", 200, "synthetic-site-1\n", second.Generation);
        await Http("removed-name", 20000, "one.example", 404, null, second.Generation);
        reloads = fault.Reloads;
        Require(await engine.PublishAsync(operation, Bootstrap, first, Allow, default) == applied && fault.Reloads == reloads, "historical replay");

        var empty = StaticSiteRuntimePlan.Create(StaticSiteConfiguration.Create([], []), first);
        var removed = await engine.PublishAsync(Guid.NewGuid(), second.Generation, empty, Allow, default);
        Require(removed.Outcome == "Applied", "remove final site"); receipts.Add(removed);
        foreach (var port in new[] { 20000, 20001 })
        {
            var closed = await runner.RunAsync("/usr/bin/docker", ["exec", cid, "/bin/busybox", "nc", "-w", "2", "127.0.0.1", port.ToString(CultureInfo.InvariantCulture)],
                "", TimeSpan.FromSeconds(5), "QA_CLOSED_LISTENER", default, acceptedExitCodes: ExitZeroOrOne);
            Require(closed.ExitCode == 1 && closed.StandardOutput.Length == 0, "removed listener closed");
        }
        var stable = Plan("stable.example", first);
        var restoredSites = await engine.PublishAsync(Guid.NewGuid(), empty.Generation, stable, Allow, default);
        Require(restoredSites.Outcome == "Applied", "re-add sites"); receipts.Add(restoredSites);
        await Http("re-added", 20000, "stable.example", 200, "synthetic-site-1\n", stable.Generation);

        var broken = Plan("broken.example", first);
        fault.CorruptNextReload = true;
        var failed = await engine.PublishAsync(Guid.NewGuid(), stable.Generation, broken, Allow, default);
        Require(failed.Outcome == "Restored", "actual nginx failed reload restores"); receipts.Add(failed);
        await Http("failed-reload-old-still-live", 20000, "stable.example", 200, "synthetic-site-1\n", stable.Generation);
        var healthy = await new StaticSitePublication(root, fault).ObserveAsync(default);
        Require(!healthy.HasUnresolvedIntent && healthy.RuntimeMatch == "Current", "new Agent observes stable receipt");

        var interrupted = Plan("restart.example", first);
        fault.StopNextReload = true;
        var unknownOperation = Guid.NewGuid();
        var unknown = await engine.PublishAsync(unknownOperation, stable.Generation, interrupted, Allow, default);
        Require(unknown.Outcome == "Unknown", "stopped runtime must be unknown"); receipts.Add(unknown);
        Require(File.Exists(Path.Combine(root, "pending.json")), "durable fence");
        await runner.RunAsync("/usr/bin/docker", ["start", cid], null, TimeSpan.FromSeconds(15), "QA_RESTART", default);
        var restarted = new StaticSitePublication(root, fault);
        var stateBefore = StateHashes(root);
        var observed = await restarted.ObserveAsync(default);
        Require(observed.HasUnresolvedIntent && observed.RuntimeMatch == "Target" && observed.CurrentGeneration == interrupted.Generation,
            "read-only recovery observation");
        reloads = fault.Reloads;
        await Refuse("unknown-same-operation-fenced", () => restarted.PublishAsync(unknownOperation, stable.Generation, interrupted, Allow, default));
        await Refuse("unknown-new-operation-fenced", () => restarted.PublishAsync(Guid.NewGuid(), stable.Generation, interrupted, Allow, default));
        Require(fault.Reloads == reloads && StateHashes(root) == stateBefore, "observation and refused retries do not mutate durable state");
        await Http("actual-runtime-restart-target-observed", 20000, "restart.example", 200, "synthetic-site-1\n", interrupted.Generation);
        var recoveryRefusals = new List<string>();
        var inspectedUnknown = await restarted.InspectOperationAsync(unknownOperation, stable.Generation, interrupted, default);
        Require(inspectedUnknown.State == "Pending" && inspectedUnknown.RuntimeMatch == "Target", "operation-specific pending observation");
        await RecoveryRefuse("wrong-operation", () => restarted.InspectOperationAsync(Guid.NewGuid(), stable.Generation, interrupted, default));
        await RecoveryRefuse("conflicting-decision", () => restarted.ConfirmObservedAsync(unknownOperation, stable.Generation, interrupted, "Restored", Allow, default));
        var authChecks = 0;
        await RecoveryRefuse("late-authorization", () => restarted.ConfirmObservedAsync(unknownOperation, stable.Generation, interrupted, "Applied",
            _ => ++authChecks == 2 ? throw new UnauthorizedAccessException() : Task.CompletedTask, default));
        Require(authChecks == 2 && StateHashes(root) == stateBefore, "late recovery denial leaves exact pending bytes");
        await RecoveryRefuse("discard-started", () => restarted.DiscardUnstartedAsync(unknownOperation, stable.Generation, interrupted, Allow, default));
        var recovered = await restarted.ConfirmObservedAsync(unknownOperation, stable.Generation, interrupted, "Applied", Allow, default);
        Require(recovered.Outcome == "Applied" && !File.Exists(Path.Combine(root, "pending.json")) && fault.Reloads == reloads,
            "explicit target confirmation without another reload");
        var recoveredHash = StateHashes(root);
        Require(recovered == await restarted.ConfirmObservedAsync(unknownOperation, stable.Generation, interrupted, "Applied", Allow, default) &&
            recoveredHash == StateHashes(root), "settled recovery replay keeps receipt bytes");
        var discardedOperation = Guid.NewGuid(); var discardedPlan = Plan("never-applied.example", first);
        var discarded = await restarted.DiscardUnstartedAsync(discardedOperation, interrupted.Generation, discardedPlan, Allow, default);
        Require(discarded.Outcome == "Restored" && discarded.FailureCode == "SITE_PUBLICATION_DISCARDED" &&
            discarded == await restarted.PublishAsync(discardedOperation, interrupted.Generation, discardedPlan, Allow, default) && fault.Reloads == reloads,
            "durable unstarted discard fences the late apply");
        Require((await restarted.InspectOperationAsync(discardedOperation, interrupted.Generation, discardedPlan, default)).State == "Settled", "discard permanent receipt");
        async Task RecoveryRefuse(string name, Func<Task> action)
        {
            try { await action(); }
            catch (Exception error) when (error is InvalidOperationException or UnauthorizedAccessException) { recoveryRefusals.Add(name); return; }
            throw new InvalidOperationException("Expected recovery refusal: " + name);
        }
        var result = new { receipts, requests, refusals, reloadCalls = fault.Reloads, observed, immutableStateAfterObservation = true,
            actualNativeSyntaxRefusal = true, actualFailedReloadRestored = true, lastSiteRemovedListenersClosed = true,
            actualContainerStopStartUnknownFenced = true, recoveryRefusals, recovered, discarded, finalGeneration = interrupted.Generation,
            explicitObservedRecoveryNoReload = fault.Reloads == reloads, durableDiscardLateApplyFenced = true,
            registeredPublicService = false, installedHostAccepted = false };
        File.WriteAllText(args[5], JsonSerializer.Serialize(result, JsonOptions));
        Console.WriteLine("SITE_PUBLICATION_NATIVE_SCENARIOS_PASSED");

        async Task Refuse(string name, Func<Task> action)
        {
            try { await action(); }
            catch (Exception error) when (error is InvalidOperationException or UnauthorizedAccessException)
            { refusals.Add(name); return; }
            throw new InvalidOperationException("Expected native refusal: " + name);
        }
        async Task Http(string name, int port, string host, int status, string? body, string generation, string path = "/")
        {
            var response = await runner.RunAsync("/usr/bin/docker", ["exec", "-i", cid, "/bin/busybox", "nc", "-w", "2", "127.0.0.1", port.ToString(CultureInfo.InvariantCulture)],
                "GET " + path + " HTTP/1.0\r\nHost: " + host + "\r\nCookie: syntheticPrivate=cookie-marker\r\nAuthorization: Bearer synthetic-authorization-marker\r\nConnection: close\r\n\r\n",
                TimeSpan.FromSeconds(5), "QA_HTTP", default);
            var parts = response.StandardOutput.Split("\r\n\r\n", 2);
            Require(parts.Length == 2 && int.Parse(parts[0].Split(' ')[1], CultureInfo.InvariantCulture) == status &&
                parts[0].Contains("X-WhaleDeck-Site-Generation: " + generation, StringComparison.Ordinal) &&
                (body is null || parts[1] == body) && !response.StandardOutput.Contains("synthetic-hidden-marker", StringComparison.Ordinal), name);
            requests.Add(new { name, port, status, generation, responseSha256 = Hash(response.StandardOutput) });
        }
    }

    private static string StateHashes(string root) => string.Join('|', Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
        .Order(StringComparer.Ordinal).Select(file => Path.GetRelativePath(root, file) + ":" + Hash(File.ReadAllText(file))));
    private static string Hash(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    private static Task Allow(CancellationToken token) { token.ThrowIfCancellationRequested(); return Task.CompletedTask; }
    private static void Require(bool condition, string name) { if (!condition) throw new InvalidOperationException("Native publication check failed: " + name); }
    private static StaticSiteRuntimePlan Plan(string firstName, StaticSiteRuntimePlan? allocated = null) => StaticSiteRuntimePlan.Create(StaticSiteConfiguration.Create([
        new(First, [new("127.0.0.1", 18080)], [firstName, "alias.example"]),
        new(Second, [new("127.0.0.1", 18081)], [], true),
        new(Third, [new("127.0.0.1", 18080)], ["other.example"])
    ], [new("0.0.0.0", 8080)]), allocated);

    private sealed class FaultRuntime(DockerStaticSiteRuntime inner, BoundedProcessRunner runner, string root) : IStaticSitePublicationRuntime
    {
        public string InstanceId => inner.InstanceId;
        public string TopologySha256 => inner.TopologySha256;
        internal int Reloads { get; private set; }
        internal bool CorruptNextReload { get; set; }
        internal bool StopNextReload { get; set; }
        internal string? HoldNextReloadMarker { get; set; }
        public Task CheckIdentityAsync(CancellationToken token) => inner.CheckIdentityAsync(token);
        public Task ValidateAsync(string generation, CancellationToken token) => inner.ValidateAsync(generation, token);
        public Task VerifyAsync(string generation, IReadOnlyList<SiteRuntimeProbe> probes, CancellationToken token) => inner.VerifyAsync(generation, probes, token);
        public async Task ReloadAsync(CancellationToken token)
        {
            Reloads++;
            if (CorruptNextReload)
            {
                CorruptNextReload = false;
                var current = File.ReadAllText(Path.Combine(root, "current.conf"));
                var generation = current.Split("X-WhaleDeck-Site-Generation ")[1].Split(' ')[0];
                File.WriteAllText(Path.Combine(root, "generations", generation, "sites.conf"), "invalid_synthetic_private_config;\n");
            }
            if (StopNextReload)
            {
                StopNextReload = false;
                await runner.RunAsync("/usr/bin/docker", ["stop", "--time", "5", InstanceId], null, TimeSpan.FromSeconds(15), "QA_STOP", token);
            }
            await inner.ReloadAsync(token);
            if (HoldNextReloadMarker is { } marker)
            {
                HoldNextReloadMarker = null;
                File.WriteAllText(marker, JsonSerializer.Serialize(new { phase = "after-durable-intent-and-native-reload", pid = Environment.ProcessId }));
                File.SetUnixFileMode(marker, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
            }
        }
    }
}
