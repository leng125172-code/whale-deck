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
using WhaleDeck.Application.Models;
using WhaleDeck.Domain.Entities;

if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException();
await ProvisionProbe.RunAsync(args);

[SupportedOSPlatform("linux")]
internal static class ProvisionProbe
{
    private static readonly Guid First = Guid.Parse("11111111-1111-4111-8111-111111111111");
    private static readonly Guid Second = Guid.Parse("22222222-2222-4222-8222-222222222222");
    private static readonly Guid Third = Guid.Parse("33333333-3333-4333-8333-333333333333");
    private static readonly string Bootstrap = new('0', 64);
    private static readonly string[] ContentActions = ["files-stat", "files-download", "files-upload"];
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    internal static async Task RunAsync(string[] args)
    {
        if (args.Length == 1 && (args[0] is "policy-observe" or "policy-plan-stopped") ||
            args.Length == 2 && (args[0] is "policy-resume-confirmed" or "policy-resume-observe" or "policy-resume-complete"))
        {
            var observationConfiguration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
                { ["Agent:RequireResourceRegistry"] = "true" }).Build();
            using var observedRegistration = WebsiteRuntimeRegistration.Load(observationConfiguration)
                ?? throw new InvalidOperationException("Enabled policy required for read-only observation.");
            var observedPolicyBytes = File.ReadAllBytes("/etc/whaledeck/site-runtime.json");
            var observedResourcesBytes = File.ReadAllBytes("/etc/whaledeck/resources.json");
            using var observedDocument = JsonDocument.Parse(observedPolicyBytes);
            var observedRoot = observedDocument.RootElement;
            using var observedContent = RegisteredSiteContent.Open("/etc/whaledeck/file-roots.json", "/etc/whaledeck/managed-paths.json");
            var observedAllocation = StaticSiteRuntimePlan.CreateAllocated(StaticSiteConfiguration.Create([], []),
                observedRoot.GetProperty("allocation").EnumerateArray().Select(value => new SiteListener(
                    value.GetProperty("address").GetString()!, value.GetProperty("port").GetInt32())).ToArray());
            var observedReserved = observedRoot.GetProperty("protectedListeners").EnumerateArray().Select(value => new SiteListener(
                value.GetProperty("address").GetString()!, value.GetProperty("port").GetInt32())).ToArray();
            var observedManager = new SiteRuntimeProvisioning(new BoundedProcessRunner(), new ResourceRegistry(observationConfiguration),
                observedRoot.GetProperty("resourceId").GetString()!, observedRoot.GetProperty("imageId").GetString()!,
                observedRoot.GetProperty("runtimeUser").GetString()!, observedContent, existingOnly: true);
            using var observedTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            Task ObservedAuthorize(CancellationToken token)
            {
                token.ThrowIfCancellationRequested();
                if (!File.ReadAllBytes("/etc/whaledeck/site-runtime.json").AsSpan().SequenceEqual(observedPolicyBytes) ||
                    !File.ReadAllBytes("/etc/whaledeck/resources.json").AsSpan().SequenceEqual(observedResourcesBytes))
                    throw new InvalidOperationException("WEBSITE_RUNTIME_REGISTRATION_CHANGED");
                using var checkedRegistration = WebsiteRuntimeRegistration.Load(observationConfiguration)
                    ?? throw new InvalidOperationException("Enabled policy required.");
                return Task.CompletedTask;
            }
            try
            {
                if (args.Length == 2)
                {
                    using var confirmation = JsonDocument.Parse(File.ReadAllBytes(args[1]));
                    var confirmedPlan = confirmation.RootElement.GetProperty("stoppedResumePlan").Deserialize<SiteRuntimeResumePlan>()
                        ?? throw new InvalidOperationException("Confirmed maintenance plan required.");
                    if (args[0] == "policy-resume-observe")
                    {
                        var observation = await observedManager.ObserveResumeAsync(confirmedPlan, observedAllocation, ObservedAuthorize, observedTimeout.Token);
                        Console.WriteLine(JsonSerializer.Serialize(new { resumeObservation = observation }));
                    }
                    else
                    {
                        var completion = args[0] == "policy-resume-confirmed"
                            ? await observedManager.ResumeStoppedAsync(confirmedPlan, observedAllocation, observedReserved, ObservedAuthorize, observedTimeout.Token)
                            : await observedManager.ConfirmResumeAsync(confirmedPlan, observedAllocation, ObservedAuthorize, observedTimeout.Token);
                        Console.WriteLine(JsonSerializer.Serialize(new { resumeReceipt = completion }));
                    }
                    return;
                }
                if (args[0] == "policy-plan-stopped")
                {
                    var stoppedPlan = await observedManager.PlanStoppedResumeAsync(Guid.ParseExact(observedRoot.GetProperty("operationId").GetString()!, "N"),
                        observedAllocation, observedReserved, ObservedAuthorize, observedTimeout.Token);
                    Console.WriteLine(JsonSerializer.Serialize(new { stoppedResumePlan = stoppedPlan, noRuntimeStarted = true }));
                    return;
                }
                _ = await observedManager.OpenRegisteredPublicationAsync(observedAllocation, observedReserved,
                    (_, token) => { token.ThrowIfCancellationRequested(); return Task.CompletedTask; }, observedTimeout.Token);
                Console.WriteLine(JsonSerializer.Serialize(new { readOnlyRegisteredRuntime = true, contentFingerprint = observedContent.Fingerprint }));
            }
            catch (InvalidOperationException error)
            {
                var observedCode = error.Message.StartsWith("SITE_RUNTIME_COMMAND_FAILED", StringComparison.Ordinal)
                    ? "SITE_RUNTIME_COMMAND_FAILED" : error.Message.All(value => char.IsAsciiLetterUpper(value) || value == '_')
                        ? error.Message : "READ_ONLY_OBSERVATION_REJECTED";
                Console.WriteLine(JsonSerializer.Serialize(new { readOnlyRegisteredRuntime = false, observedCode, contentFingerprint = observedContent.Fingerprint }));
            }
            return;
        }
        if (args.Length == 1 && args[0] == "policy-defaults")
        {
            const string profile = "/etc/whaledeck/site-runtime.json";
            const string state = "/var/lib/whaledeck-agent/sites";
            var policyBytes = File.ReadAllBytes(profile);
            var configuration = new ConfigurationBuilder().Build();
            using var first = WebsiteRuntimeRegistration.Load(configuration)
                ?? throw new InvalidOperationException("Generated enabled installation policy was not loaded.");
            using var replay = WebsiteRuntimeRegistration.Load(configuration)
                ?? throw new InvalidOperationException("Generated installation policy could not be reopened.");
            Require(File.ReadAllBytes(profile).AsSpan().SequenceEqual(policyBytes), "default-path policy read must preserve all bytes");
            Require(!Directory.EnumerateFileSystemEntries(state).Any(), "policy loading must not create a runtime");
            using var policy = JsonDocument.Parse(policyBytes);
            Console.WriteLine(JsonSerializer.Serialize(new { defaultRootOwnerPassed = true, defaultMetadataPathsPassed = true,
                policyReadOnlyReplay = true, runtimeNotCreatedByRead = true,
                runtimeUser = policy.RootElement.GetProperty("runtimeUser").GetString(),
                operationId = policy.RootElement.GetProperty("operationId").GetString(),
                imageId = policy.RootElement.GetProperty("imageId").GetString(),
                profileSha256 = Convert.ToHexStringLower(SHA256.HashData(policyBytes)) }));
            return;
        }
        if (args[0].StartsWith("installed-", StringComparison.Ordinal))
        {
            await InstalledWebsiteAgentProbe.RunAsync(args);
            return;
        }
        if (args[0] == "owned-content")
        {
            var fixture = args[1]; var runtimeUser = args[3];
            var rootFile = Path.Combine(fixture, "metadata", "file-roots.json");
            var managed = Path.Combine(fixture, "metadata", "managed-paths.json");
            using var owned = RegisteredSiteContent.Open(rootFile, managed); // Actual default owner 0, not a QA override.
            owned.RequireReadable(runtimeUser); owned.RequireCurrent();
            using var reopened = RegisteredSiteContent.Open(rootFile, managed);
            Require(owned.Fingerprint == reopened.Fingerprint, "root-owned metadata fresh read");
            Require(File.ReadAllText(Path.Combine(owned.Path, "root-owned.txt")) == "synthetic-root-owned-content\n", "nonroot reads root-owned content");
            var registrationDenials = 0;
            foreach (var pair in new[] { (Roots: "wrong-owner.json", Profile: "managed-paths.json"),
                (Roots: "alias-roots.json", Profile: "alias-managed.json"), (Roots: "writable-roots.json", Profile: "writable-managed.json") })
            {
                try { using var invalid = RegisteredSiteContent.Open(Path.Combine(fixture, "metadata", pair.Roots), Path.Combine(fixture, "metadata", pair.Profile)); }
                catch (InvalidOperationException) { registrationDenials++; continue; }
                throw new InvalidOperationException("Expected root-owned registration refusal: " + pair.Roots);
            }
            Require(File.GetUnixFileMode(managed) == (UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead), "actual root-group metadata0640");
            Require((File.GetUnixFileMode(owned.Path) & UnixFileMode.SetGroup) != 0, "actual root-owned setgid source");
            var writeDenied = false;
            try { File.WriteAllText(managed, "should-never-write"); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { writeDenied = true; }
            Require(writeDenied && registrationDenials == 3, "nonroot cannot edit installed metadata");
            var installedRegistrationDenials = InstalledWebsiteRegistrationProbe.Check(fixture);
            Console.WriteLine(JsonSerializer.Serialize(new { metadataOwner = 0, runtimeUser, denied = registrationDenials,
                installedRegistrationDenials, installedRegistrationReadOnlyReplay = true, writeDenied, metadataMode = "640", sourceSetgid = true, defaultRootOwnerPassed = true }));
            return;
        }
        var mode = args[0]; var lab = args[1]; var image = args[2]; var user = args[3];
        var port = int.Parse(args[4], CultureInfo.InvariantCulture); var operation = Guid.Parse(args[5]);
        var registry = new ResourceRegistry(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        { ["Agent:ResourceRegistryFile"] = Path.Combine(lab, "resources.json"), ["Agent:RequireResourceRegistry"] = "true" }).Build());
        var runner = new BoundedProcessRunner();
        var metadataOwner = uint.Parse(user.Split(':')[0], CultureInfo.InvariantCulture);
        using var registeredContent = RegisteredSiteContent.Open(Path.Combine(lab, "file-roots.json"), Path.Combine(lab, "managed-paths.json"), metadataOwner);
        SiteRuntimeProvisioning Manager(string id) => new(runner, registry, "qa.site-" + id, image, user,
            id is "main" or "crash" or "worker" ? registeredContent : null);
        string Root(string id) => registry.Require("qa.site-" + id, "site-publish").Path!;
        if (mode == "tls-runtime")
        {
            var tlsManager = Manager("worker"); var tlsAllocation = Plan(port, "one.example");
            var tlsReceipt = await tlsManager.CreateAsync(operation, tlsAllocation, [], Allow, default);
            Require(tlsReceipt.Outcome == "Ready", "actual TLS test runtime created");
            File.WriteAllText(Path.Combine(lab, "tls-runtime-receipt.json"), JsonSerializer.Serialize(tlsReceipt, JsonOptions));
            await NativeSiteTlsRuntimeProbe.RunAsync(tlsManager.Bind(tlsReceipt, tlsAllocation), tlsAllocation, Root("worker"), lab);
            return;
        }
        if (mode == "worker")
        {
            var workerManager = Manager("worker");
            var initial = Plan(port, "worker-allocation.example");
            var workerAllocation = StaticSiteRuntimePlan.CreateAllocated(initial.HostConfiguration,
                [.. initial.Bindings.Select(b => b.Host), new SiteListener("127.0.0.2", port + 1)]);
            var workerReceipt = await workerManager.CreateAsync(operation, workerAllocation, [], Allow, default);
            Require(workerReceipt.Outcome == "Ready", "actual Worker runtime created");
            File.WriteAllText(Path.Combine(lab, "worker-runtime-receipt.json"), JsonSerializer.Serialize(workerReceipt, JsonOptions));
            var workerHost = await WebsitePublicationRpcHost.OpenAsync(workerManager, workerAllocation, [], default);
            await NativeWebsiteWorkerProbe.RunAsync(workerHost, lab, user, Root("worker"), port, First);
            return;
        }
        if (mode is "hold" or "recover")
        {
            var manager = Manager("crash"); var plan = Plan(port, "one.example");
            var crashReceipt = await manager.CreateAsync(operation, plan, [], Allow, default);
            Require(crashReceipt.Outcome == "Ready", "crash fixture ready");
            var observed = await manager.ObserveAsync(plan, default);
            Require(observed.Outcome == "Ready" && !observed.HasUnresolvedIntent, "crash fixture observed");
            var host = await WebsitePublicationRpcHost.OpenAsync(manager, plan, [], default);
            var crashEndpoint = await manager.OpenRegisteredPublicationAsync(plan, [], (_, ct) => Allow(ct), default);
            var one = StaticSiteRuntimePlan.Create(StaticSiteConfiguration.Create([plan.HostConfiguration.Sites.Single(site => site.Id == First)], []), plan);
            var empty = StaticSiteRuntimePlan.CreateAllocated(StaticSiteConfiguration.Create([], []), crashEndpoint.Binding.Allocation);
            var crashDispatch = Dispatch(empty, one, crashEndpoint.Binding, 1, operation, operation);
            await using var crashRpc = await RegisteredWebsiteRpcProbe.OpenAsync(host, lab, user, mode == "hold" ? "h" : "r", holdReply: mode == "hold" ? async reply =>
            {
                Require(reply.Receipt.Outcome == "Applied", "actual private RPC host applied before withheld reply");
                File.WriteAllText(Path.Combine(lab, "hold-ready.json"), JsonSerializer.Serialize(new { receipt = crashReceipt, observed,
                    publication = WhaleDeck.Infrastructure.Agent.WebsitePublicationWire.Receipt(reply.Receipt), bodySha256 = reply.RequestBodySha256,
                    actualRpcReplyWithheldAfterPermanentReceipt = true }, JsonOptions));
                await Task.Delay(Timeout.InfiniteTimeSpan);
            } : null);
            if (mode == "hold") { _ = await crashRpc.Gateway.ApplyAsync(crashDispatch, default); throw new InvalidOperationException("Held RPC reply unexpectedly returned"); }
            var recovered = await crashRpc.Gateway.InspectAsync(crashDispatch, default);
            Require(recovered.State == "Settled" && recovered.Receipt?.Outcome == "Applied", "fresh private RPC reads permanent publication receipt");
            using var original = JsonDocument.Parse(File.ReadAllText(Path.Combine(lab, "hold-ready.json")));
            Require(original.RootElement.GetProperty("publication").Deserialize<WebsitePublicationReceipt>() == recovered.Receipt &&
                original.RootElement.GetProperty("bodySha256").GetString() == WhaleDeck.Contracts.WebsitePublicationBinding.Hash(
                    WhaleDeck.Infrastructure.Agent.WebsitePublicationWire.Request(crashDispatch)),
                "fresh private RPC retains exact publication receipt");
            File.WriteAllText(Path.Combine(lab, "recovered.json"), JsonSerializer.Serialize(new { receipt = crashReceipt, observed,
                publication = recovered.Receipt, bodySha256 = WhaleDeck.Contracts.WebsitePublicationBinding.Hash(
                    WhaleDeck.Infrastructure.Agent.WebsitePublicationWire.Request(crashDispatch)), actualFreshRpcReceiptAfterServerKill = true }, JsonOptions));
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
            var content = Path.Combine(registeredContent.Path, site.ToString("N"), "public"); Directory.CreateDirectory(content);
            var decoy = Path.Combine(root, "content", site.ToString("N"), "public"); Directory.CreateDirectory(decoy); File.WriteAllText(Path.Combine(decoy, "index.html"), "wrong-legacy-content-root\n");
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
        var endpoint = await main.OpenRegisteredPublicationAsync(allocation, [], (_, ct) => Allow(ct), default);
        var dispatch = Dispatch(allocation, second, endpoint.Binding, 2);
        var rpcHost = await WebsitePublicationRpcHost.OpenAsync(main, allocation, [], default);
        await using var rpc = await RegisteredWebsiteRpcProbe.OpenAsync(rpcHost, lab, user, "m");
        var secondReceipt = await rpc.Gateway.ApplyAsync(dispatch, default);
        Require(secondReceipt.Outcome == "Applied", "registered host endpoint applies immutable dispatch");
        var dispatchStable = Hashes(root);
        var settled = await rpc.Gateway.InspectAsync(dispatch, default);
        Require(settled.State == "Settled" && !settled.HasUnresolvedIntent && settled.Receipt == secondReceipt && dispatchStable == Hashes(root),
            "registered endpoint reads exact receipt without writes");
        var rpcRefusals = await rpc.CheckGuardsAsync(dispatch);
        Require(dispatchStable == Hashes(root), "private RPC refusals do not change permanent state");
        await using (var deniedPeer = await RegisteredWebsiteRpcProbe.OpenAsync(rpcHost, lab, user, "d", denyPeer: true))
            await deniedPeer.RequirePeerDeniedAsync(dispatch);
        var dispatchRefusals = new List<string>();
        await DispatchRefuse("private-content-fallback", () => guard.OpenRegisteredPublicationAsync(allocation, [], (_, ct) => Allow(ct), default));
        var otherRuntime = WebsiteRuntimeBinding.Create(endpoint.Binding.HostResourceId, endpoint.Binding.ContentRootId,
            new('e', 64), endpoint.Binding.TopologySha256, endpoint.Binding.Allocation);
        await DispatchRefuse("different-runtime", () => endpoint.ApplyAsync(Dispatch(allocation, second, otherRuntime, 2), default));
        var lateCalls = 0;
        var lateEndpoint = await main.OpenRegisteredPublicationAsync(allocation, [], (_, ct) =>
            ++lateCalls == 2 ? throw new UnauthorizedAccessException("Synthetic late current caller revocation") : Allow(ct), default);
        var lateDispatch = Dispatch(second, Plan(port, "late.example", allocation), endpoint.Binding, 3);
        await DispatchRefuse("late-current-authority", () => lateEndpoint.ApplyAsync(lateDispatch, default));
        Require(lateCalls == 2 && !File.Exists(Path.Combine(root, "pending.json")) &&
            !File.Exists(Path.Combine(root, "receipts", lateDispatch.OperationId.ToString("N") + ".json")), "late dispatch stopped before live intent");
        var unregistered = await endpoint.InspectAsync(lateDispatch, default);
        Require(unregistered.State == "Unregistered" && unregistered.Receipt is null && !unregistered.HasUnresolvedIntent,
            "unregistered remains inconclusive and is not fabricated as restored");
        await Http("updated-host", "127.0.0.1", "updated.example", 200, "synthetic-site-one\n", second.Generation);
        await Http("removed-host", "127.0.0.1", "one.example", 404, null, second.Generation);
        var before = await Inspect(receipt.ContainerId!);
        await runner.RunAsync("/usr/bin/docker", ["stop", "--time", "5", receipt.ContainerId!], null, TimeSpan.FromSeconds(15), "QA_STOP", default);
        await DispatchRefuse("stopped-runtime-inspection", () => endpoint.InspectAsync(dispatch, default));
        await runner.RunAsync("/usr/bin/docker", ["start", receipt.ContainerId!], null, TimeSpan.FromSeconds(15), "QA_START", default);
        var after = await Inspect(receipt.ContainerId!);
        Require(before != after, "actual container PID and start changed");
        File.WriteAllText(Path.Combine(lab, "main-process-restart.json"), JsonSerializer.Serialize(new { before, after }, JsonOptions));
        Require((await Manager("main").ObserveAsync(allocation, default)).Outcome == "Ready", "reconstructed lifecycle observes exact runtime");
        Require(await main.CreateAsync(operation, allocation, [], Allow, default) == receipt, "replay after actual restart");
        Require((await endpoint.InspectAsync(dispatch, default)).Receipt == secondReceipt, "same registered endpoint rechecks actual restarted container");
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
            Require(failed.Failure is { Step: "start-container", Kind: "Rejected", ElapsedMilliseconds: >= 0 },
                "late bind failure identified at docker start");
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
        Require(denied.Failure is { Step: "authorize-create", Kind: "Denied", ElapsedMilliseconds: >= 0 },
            "revocation identified before docker create");
        Require(denied.Outcome == "Unknown" && denied.NetworkId is not null && denied.ContainerId is null, "late revoke stops before container creation"); receipts.Add(denied);
        var revokeBefore = Hashes(Root("revoked"));
        Require((await revoked.ObserveAsync(Plan(port + 2, "revoked.example"), default)).HasUnresolvedIntent, "revoked pending");
        Require(revokeBefore == Hashes(Root("revoked")), "revoked observation read-only");
        var contentRefusals = new List<string>();
        var rootsPath = Path.Combine(lab, "file-roots.json"); var profilePath = Path.Combine(lab, "managed-paths.json");
        var originalPolicy = File.ReadAllText(rootsPath); var retained = registeredContent.Path + ".retained";
        Directory.Move(registeredContent.Path, retained);
        await ContentRefuse("missing-source-runtime", () => runtime.CheckIdentityAsync(default));
        await ContentRefuse("missing-source-replay", () => main.CreateAsync(operation, allocation, [], Allow, default));
        Require(!Directory.Exists(registeredContent.Path), "missing source never creates fallback");
        Directory.CreateDirectory(registeredContent.Path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        await ContentRefuse("replaced-source-runtime", () => runtime.CheckIdentityAsync(default));
        using (var replacement = RegisteredSiteContent.Open(rootsPath, profilePath, metadataOwner))
        {
            var replaced = new SiteRuntimeProvisioning(runner, registry, "qa.site-main", image, user, replacement);
            await ContentRefuse("replaced-source-fresh-replay", () => replaced.CreateAsync(operation, allocation, [], Allow, default));
        }
        Directory.Delete(registeredContent.Path); Directory.Move(retained, registeredContent.Path);
        File.WriteAllText(rootsPath, originalPolicy.Replace("files-upload", "files-denied", StringComparison.Ordinal));
        await ContentRefuse("revoked-source-policy", () => runtime.CheckIdentityAsync(default));
        File.WriteAllText(rootsPath, originalPolicy); registeredContent.RequireCurrent();
        var guardedRoot = Path.Combine(Root("guard"), "sites"); Directory.CreateDirectory(guardedRoot, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var guardedPolicy = Path.Combine(lab, "guarded-file-roots.json"); var guardedProfile = Path.Combine(lab, "guarded-managed-paths.json");
        File.WriteAllText(guardedProfile, JsonSerializer.Serialize(new { schemaVersion = 1, dataRoot = Root("guard") }));
        var ownerGid = uint.Parse(user.Split(':')[1], CultureInfo.InvariantCulture);
        File.WriteAllText(guardedPolicy, JsonSerializer.Serialize(new[] { new { id = RegisteredSiteContent.RootId, type = "FileRoot", externalId = "网站文件",
            protectionLevel = "Managed", path = guardedRoot, ownerUid = metadataOwner, ownerGid,
            allowedActions = ContentActions } }));
        File.SetUnixFileMode(guardedProfile, UnixFileMode.UserRead | UnixFileMode.UserWrite); File.SetUnixFileMode(guardedPolicy, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        using (var guardedContent = RegisteredSiteContent.Open(guardedPolicy, guardedProfile, metadataOwner))
            await ContentRefuse("runtime-state-overlap", () => { _ = new SiteRuntimeProvisioning(runner, registry, "qa.site-guard", image, user, guardedContent); return Task.CompletedTask; });
        Directory.Delete(guardedRoot);

        // Create a fully valid owned network-none fixture first. Restart it with a different directory
        // behind the SAME Docker source pathname, then restore the registered pathname. Only the
        // actual mounted inode differs; labels, resource, source text and all hardening remain valid.
        Directory.Move(registeredContent.Path, retained);
        Directory.CreateDirectory(registeredContent.Path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        using (var mountedPolicy = RegisteredSiteContent.Open(rootsPath, profilePath, metadataOwner))
        {
            var wrongRoot = Root("wrong-content"); var wrongResource = registry.Require("qa.site-wrong-content", "site-publish");
            StaticSitePublication.Initialize(wrongRoot, allocation.TopologySha256);
            File.WriteAllText(Path.Combine(wrongRoot, "run-nginx.sh"), EmbeddedBridge());
            File.SetUnixFileMode(Path.Combine(wrongRoot, "run-nginx.sh"), UnixFileMode.UserRead | UnixFileMode.UserWrite);
            var create = await runner.RunAsync("/usr/bin/docker", ["create", "--name", wrongResource.ExternalId,
                "--label", "io.whaledeck.protected=true", "--label", "io.whaledeck.site-host.resource=" + wrongResource.Id,
                "--label", "io.whaledeck.site-host.provision=" + operation.ToString("N"), "--label", "io.whaledeck.site-host.content=" + mountedPolicy.Fingerprint,
                "--network", "none", "--read-only", "--user", user, "--cap-drop", "ALL", "--security-opt", "no-new-privileges", "--pids-limit", "64",
                "--memory", "128m", "--cpus", "0.5", "--no-healthcheck", "--restart", "unless-stopped", "--log-driver", "local",
                "--log-opt", "max-size=1m", "--log-opt", "max-file=1", "--log-opt", "compress=false", "--tmpfs", "/tmp:rw,noexec,nosuid,size=16m,mode=1777",
                "--mount", "type=bind," + Csv("src=" + wrongRoot) + ",dst=/runtime,readonly",
                "--mount", "type=bind," + Csv("src=" + registeredContent.Path) + ",dst=/srv/whaledeck/sites,readonly",
                "--entrypoint", "/bin/sh", image, "/runtime/run-nginx.sh", "--managed-runtime"], null, TimeSpan.FromSeconds(15), "QA_WRONG_CONTENT_CREATE", default);
            var wrongCid = create.StandardOutput.Trim();
            await runner.RunAsync("/usr/bin/docker", ["start", wrongCid], null, TimeSpan.FromSeconds(15), "QA_WRONG_CONTENT_START", default);
            var wrongRuntime = new DockerStaticSiteRuntime(runner, registry, wrongResource.Id, wrongCid, image, allocation.TopologySha256, user, content: mountedPolicy);
            await wrongRuntime.CheckIdentityAsync(default); // All other identity checks pass before the directory swap.
            await runner.RunAsync("/usr/bin/docker", ["stop", "--time", "5", wrongCid], null, TimeSpan.FromSeconds(15), "QA_WRONG_CONTENT_STOP", default);
            var replacementPath = registeredContent.Path + ".replacement";
            Directory.Move(registeredContent.Path, replacementPath); Directory.Move(retained, registeredContent.Path);
            await runner.RunAsync("/usr/bin/docker", ["start", wrongCid], null, TimeSpan.FromSeconds(15), "QA_WRONG_CONTENT_RESTART", default);
            Directory.Move(registeredContent.Path, retained); Directory.Move(replacementPath, registeredContent.Path);
            mountedPolicy.RequireCurrent();
            var actual = await runner.RunAsync("/usr/bin/docker", ["exec", wrongCid, "/bin/busybox", "stat", "-c", "%d:%i:%u:%g:%a", "/srv/whaledeck/sites"], null, TimeSpan.FromSeconds(10), "QA_WRONG_CONTENT_STAT", default);
            var witnessed = false;
            try { mountedPolicy.RequireMountedIdentity(actual.StandardOutput); }
            catch (InvalidOperationException error) when (error.Message == "SITE_CONTENT_MOUNT_IDENTITY_CHANGED") { witnessed = true; }
            Require(witnessed, "actual mounted inode differs from registered descriptor");
            await ContentRefuse("wrong-mounted-directory", () => wrongRuntime.CheckIdentityAsync(default));
            Directory.Move(registeredContent.Path, replacementPath); Directory.Move(retained, registeredContent.Path); Directory.Delete(replacementPath);
        }
        registeredContent.RequireCurrent(); await runtime.CheckIdentityAsync(default);
        async Task ContentRefuse(string name, Func<Task> action)
        {
            try { await action(); }
            catch (InvalidOperationException error) when (error.Message is "SITE_CONTENT_REGISTRATION_UNSAFE" or "SITE_CONTENT_REGISTRATION_CHANGED" or
                "SITE_RUNTIME_REPLAY_MISMATCH" or "SITE_CONTENT_PROTECTED_OVERLAP" or "SITE_RUNTIME_IDENTITY_UNSAFE")
            { contentRefusals.Add(name); return; }
            throw new InvalidOperationException("Expected registered-content refusal: " + name);
        }
        File.WriteAllText(Path.Combine(lab, "scenarios.json"), JsonSerializer.Serialize(new { receipts, requests, refusals,
            exactReplayPreservedBytes = true, actualProcessRestartSameContainer = true,
            actualDockerBindFailureUnknownFenced = true, actualAuthorizationAfterNetworkStopsContainerCreation = true,
            contentRefusals, dispatchRefusals, rpcRefusals, actualPrivateUdsAndKernelPeerPolicy = true,
            registeredDispatchAppliedAndReadOnlyReceiptInspected = true,
            unregisteredDispatchRemainsInconclusive = true, registeredExternalContentUsed = true, actualMountedDirectorySwapRefused = true,
            notInstalledAgentService = true, notPublicWebsiteCenter = true }, JsonOptions));
        Console.WriteLine("SITE_RUNTIME_PROVISION_NATIVE_SCENARIOS_PASSED");

        async Task DispatchRefuse(string name, Func<Task> action)
        {
            try { await action(); }
            catch (Exception error) when (error is UnauthorizedAccessException or InvalidOperationException)
            {
                var valid = name switch
                {
                    "private-content-fallback" => error.Message == "WEBSITE_PUBLICATION_REGISTERED_CONTENT_REQUIRED",
                    "different-runtime" => error.Message == "WEBSITE_PUBLICATION_RUNTIME_CHANGED",
                    "late-current-authority" => error is UnauthorizedAccessException,
                    "stopped-runtime-inspection" => error.Message == "SITE_RUNTIME_IDENTITY_UNSAFE",
                    _ => false
                };
                Require(valid, "exact registered dispatch refusal cause " + name); dispatchRefusals.Add(name); return;
            }
            throw new InvalidOperationException("Expected registered dispatch refusal: " + name);
        }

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

    // Canonical metadata fixture for the real host endpoint; no SQL/BFF/RPC deployment is claimed.
    internal static WebsitePublicationDispatch Dispatch(StaticSiteRuntimePlan previous, StaticSiteRuntimePlan target, WebsiteRuntimeBinding binding, int version,
        Guid? key = null, Guid? leaseToken = null)
    {
        var actor = new TerminalActor("qa-registered-publisher", null, [], new('A', 64), "native-registered-dispatch", null);
        var beforeSites = version == 1 ? [] : Sites(previous, version - 1); var targetSites = Sites(target, version);
        var before = WebsitePublicationData.Serialize(beforeSites); var next = WebsitePublicationData.Serialize(targetSites);
        var command = WebsitePublicationCommand.Create(actor, key ?? Guid.NewGuid(), First, version, version - 1, version - 1, "Publish", binding);
        var lease = leaseToken ?? Guid.NewGuid();
        var row = new WebsitePublicationIntent
        {
            Id = command.Id, SiteId = First, DraftRevisionId = targetSites.Single(site => site.Draft.SiteId == First).DraftRevisionId,
            IdempotencyKey = command.IdempotencyKey, ActorSubject = actor.Subject, LoginBinding = actor.LoginBinding, TraceId = actor.TraceId,
            Action = "Publish", RequestSha256 = command.RequestSha256, HostResourceId = binding.HostResourceId, ContentRootId = binding.ContentRootId,
            RuntimeInstanceId = binding.InstanceId, TopologySha256 = binding.TopologySha256, ExpectedHostVersion = version - 1,
            ExpectedPublishedVersion = version - 1, PreviousGeneration = version == 1 ? Bootstrap : previous.Generation, TargetGeneration = target.Generation,
            AllocationJson = JsonSerializer.Serialize(binding.Allocation, WebsitePublicationData.Json), BeforeJson = before,
            BeforeSha256 = Hash(before), TargetJson = next, TargetSha256 = Hash(next), State = "Executing", LeaseToken = lease,
            CreatedAtUtc = DateTimeOffset.UnixEpoch, RootStartedAtUtc = DateTimeOffset.UnixEpoch
        };
        return WebsitePublicationDispatch.Create(actor, new(row, lease), new(binding, []));

        static WebsitePublicationSite[] Sites(StaticSiteRuntimePlan plan, int selectedVersion) => plan.HostConfiguration.Sites.Select(site =>
        {
            var revision = site.Id == First ? selectedVersion : 1;
            var id = new Guid(SHA256.HashData(Encoding.UTF8.GetBytes(site.Id.ToString("N") + ":" + revision.ToString(CultureInfo.InvariantCulture))).AsSpan(0, 16));
            return new WebsitePublicationSite(id, new(site.Id, "真实主机发布夹具", "whaledeck.files.sites", site, revision, revision,
                "Draft", DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch.AddSeconds(revision)));
        }).ToArray();
    }

    private static StaticSiteRuntimePlan Plan(int port, string name, StaticSiteRuntimePlan? allocated = null) => StaticSiteRuntimePlan.Create(StaticSiteConfiguration.Create([
        new(First, [new("127.0.0.1", port), new("::1", port)], [name, "alias.example"]),
        new(Second, [new("127.0.0.2", port)], [], true),
        new(Third, [new("127.0.0.1", port)], ["other.example"])
    ], []), allocated);
    private static Task Allow(CancellationToken token) { token.ThrowIfCancellationRequested(); return Task.CompletedTask; }
    private static void Require(bool value, string name) { if (!value) throw new InvalidOperationException("Native runtime check failed: " + name); }
    private static string EmbeddedBridge()
    {
        using var stream = typeof(SiteRuntimeProvisioning).Assembly.GetManifestResourceStream("WhaleDeck.SiteHost.RunNginx") ?? throw new InvalidOperationException();
        using var reader = new StreamReader(stream, new UTF8Encoding(false, true)); return reader.ReadToEnd();
    }
    private static string Csv(string value) => "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
    private static string Hash(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    private static string Hashes(string root) => string.Join('|', Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
        .Order(StringComparer.Ordinal).Select(path => Path.GetRelativePath(root, path) + ":" + Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path)))));
}
