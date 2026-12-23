// Run only inside a disposable, unnetworked guest with its own Docker daemon.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Configuration;
using WhaleDeck.Agent.Services;
using WhaleDeck.Contracts.Agent.V1;

var building = args is ["--build" or "--failed-build" or "--cancel-build", _];
if (File.ReadAllText("/sys/class/dmi/id/product_name").Trim() != "wd-disposable-image-qa" ||
    (!building && File.ReadAllText("/sys/class/dmi/id/product_serial").Trim() != "wd-disposable-image-qa") ||
    (building && (!File.ReadAllLines("/proc/self/status").Any(line => line.StartsWith("Uid:\t65534\t65534\t", StringComparison.Ordinal)) ||
                  !File.ReadAllLines("/proc/self/status").Contains("NoNewPrivs:\t1"))) ||
    !Directory.GetDirectories("/sys/class/net").SequenceEqual(new[] { "/sys/class/net/lo" }))
    throw new InvalidOperationException("Requires isolated image QA guest.");

if (args is ["--cache", var expected] && int.TryParse(expected, out var count) && count >= 0)
{
    using var deadline = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(135));
    var cache = new DockerBuildCache();
    ResourceSnapshot row;
    do
    {
        row = (await cache.ReadAsync(deadline.Token)).Resources.Single();
    } while (row.State == "Running");
    if (row.State != "Complete" || !row.ProtectedResource || row.Attributes["count"] != expected ||
        (count == 0 ? row.Attributes["sizeBytes"] != "0" : long.Parse(row.Attributes["sizeBytes"]) < 262144) || !row.Attributes.ContainsKey("sampledAt") ||
        row.Attributes.Keys.Count(key => key.StartsWith("idle", StringComparison.Ordinal)) != 8 ||
        new[] { 3, 7, 30, 90 }.Any(age => row.Attributes[$"idle{age}Count"] != "0" || row.Attributes[$"idle{age}Bytes"] != "0"))
        throw new InvalidOperationException("Fresh build cache does not match Docker inventory or age buckets.");
    if (count > 0) Console.WriteLine("WD_CACHE_VERIFIED");
    return;
}
var folder = Directory.CreateTempSubdirectory("wd-image-qa-");
var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
{
    ["Agent:ImageBuilds:demo"] = args is ["--build" or "--failed-build" or "--cancel-build", var hash] ? hash : null,
    ["Agent:ImagePush:0:Repository"] = "127.0.0.1:5000/library/wd-guest-fixture",
    ["Agent:PlanDirectory"] = Path.Combine(folder.FullName, "plans"),
    ["Agent:OperationDirectory"] = Path.Combine(folder.FullName, "operations"),
    ["Agent:MaintenanceStatusPath"] = Path.Combine(folder.FullName, "maintenance/status.json")
}).Build();
var store = new OperationStore(config);
var coordinator = new OperationCoordinator(store, Microsoft.Extensions.Logging.Abstractions.NullLogger<OperationCoordinator>.Instance);
using var engine = new DockerEngine(new ResourceRegistry(config), store, new PlanStore(config), config, coordinator);
if (args is ["--build" or "--failed-build" or "--cancel-build", var checksum])
{
    const string tagName = "localtest:cache";
    var resource = "build:demo:" + checksum;
    using var deadline = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(180));
    var buildOptions = new Dictionary<string, string> { ["target"] = tagName };
    var preview = await engine.PlanAsync(resource, "image-build", buildOptions, deadline.Token);
    if (!preview.Changes.Single().Contains(checksum, StringComparison.Ordinal))
        throw new InvalidOperationException("Build preview does not bind archive digest.");
    System.Threading.Tasks.Task<OperationHandle> Build() =>
        engine.RunActionAsync(resource, "image-build", buildOptions, preview.PlanHash, "build", "once", deadline.Token);
    var built = await Build();
    if (built.State != OperationState.Queued || (await Build()).OperationId != built.OperationId)
        throw new InvalidOperationException("Build acknowledgement was not stable.");
    var observedRun = false;
    var cancel = args[0] == "--cancel-build";
    var canceledAt = new System.Diagnostics.Stopwatch();
    var rpc = new OperationGrpcService(store, coordinator);
    var request = new OperationRequest { OperationId = built.OperationId };
    while (built.State is OperationState.Queued or OperationState.Running)
    {
        await System.Threading.Tasks.Task.Delay(100, deadline.Token);
        built = store.Get(built.OperationId) ?? throw new InvalidOperationException("Missing build operation.");
        if (built.State == OperationState.Running && built.Phase == "BuildStep:RUN:2/2")
        {
            observedRun = true;
            if (cancel && !canceledAt.IsRunning)
            {
                using var sleep = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("/usr/bin/pgrep")
                {
                    UseShellExecute = false, RedirectStandardOutput = true,
                    ArgumentList = { "-f", "^/usr/bin/sleep 91$" }
                }) ?? throw new InvalidOperationException("Cannot inspect the guest build step.");
                await sleep.WaitForExitAsync(deadline.Token);
                if (sleep.ExitCode == 1) continue;
                if (sleep.ExitCode != 0) throw new InvalidOperationException("Guest process check failed.");
                canceledAt.Start();
                await rpc.CancelOperation(request, null!);
            }
        }
    }
    if (cancel)
    {
        if (!observedRun || !canceledAt.IsRunning || canceledAt.Elapsed > TimeSpan.FromSeconds(30) ||
            built.State != OperationState.Canceled || built.ErrorCode.Length != 0 || built.ResultJson.Length != 0 ||
            !(await Build()).Equals(built) || !(await rpc.CancelOperation(request, null!)).Equals(built) ||
            !built.Equals(new OperationStore(config).Get(built.OperationId)))
            throw new InvalidOperationException("Canceled build did not retain its terminal state.");
        Console.WriteLine("Active RUN canceled and replay verified.");
        return;
    }
    if (args[0] == "--failed-build")
    {
        if (built.State != OperationState.Failed || built.ErrorCode != "IMAGE_BUILD_FAILED" || built.ResultJson.Length != 0)
            throw new InvalidOperationException("Unexpected failed build state: " + built.ErrorCode);
        if (built.Phase != "BuildStep:COPY:1/1" || (await Build()).Phase != built.Phase)
            throw new InvalidOperationException("Missing or inconsistent failed COPY step.");
        Console.WriteLine("Failed COPY step and replay verified.");
        Console.WriteLine("Build failure verified.");
        return;
    }
    if (built.State != OperationState.Succeeded || (await Build()).OperationId != built.OperationId)
        throw new InvalidOperationException("Build failed: " + built.ErrorCode);
    if (!observedRun) throw new InvalidOperationException("Silent RUN step was not visible during the build.");
    Console.WriteLine("Running step 2/2 observed.");
    using var proof = JsonDocument.Parse(built.ResultJson);
    if (proof.RootElement.GetProperty("imageId").GetString() != (await engine.InspectImageAsync(tagName, false, deadline.Token)).ID ||
        proof.RootElement.GetProperty("contextSha256").GetString() != checksum ||
        proof.RootElement.GetProperty("target").GetString() != tagName)
        throw new InvalidOperationException("Build receipt mismatch.");
    try { await engine.PlanAsync(resource, "image-build", buildOptions, deadline.Token); }
    catch (InvalidOperationException) { Console.WriteLine("Build receipt and existing tag verified."); return; }
    throw new InvalidOperationException("Existing build tag accepted.");
}
if (args is ["--push"])
{
    const string reference = "127.0.0.1:5000/library/wd-guest-fixture:verified";
    using var deadline = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(120));
    var id = (await engine.ListImagesAsync(deadline.Token)).Single(row => row.RepoTags?.Contains(reference) == true).ID;
    var parameters = new Dictionary<string, string> { ["target"] = reference };
    var pushPlan = await engine.PlanAsync("image:" + id, "image-push", parameters, deadline.Token);
    if (!pushPlan.Changes.Single().Contains(reference, StringComparison.Ordinal))
        throw new InvalidOperationException("Destination missing from preview.");
    System.Threading.Tasks.Task<OperationHandle> Push() =>
        engine.RunActionAsync("image:" + id, "image-push", parameters, pushPlan.PlanHash, "push", "once", deadline.Token);
    var sent = await Push();
    if (sent.State != OperationState.Succeeded || (await Push()).OperationId != sent.OperationId)
        throw new InvalidOperationException("Registry push failed: " + sent.ErrorCode);
    using var receipt = JsonDocument.Parse(sent.ResultJson);
    var digest = receipt.RootElement.GetProperty("digest").GetString();
    if (!Regex.IsMatch(digest ?? "", @"\Asha256:[a-f0-9]{64}\z"))
        throw new InvalidOperationException("Missing manifest digest.");
    File.WriteAllText("/root/confirmed-digest", digest);
    return;
}
if (args is ["--pull"])
{
    const string target = "wd-guest-fixture:verified";
    const string stale = "wd-guest-fixture:missing";
    using var deadline = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(120));
    var token = deadline.Token;
    var staleId = (await engine.InspectImageAsync(stale, false, token)).ID;
    async System.Threading.Tasks.Task<OperationHandle> Pull(string reference) =>
        await engine.RunActionAsync("", "pull", new Dictionary<string, string> { ["image"] = reference },
            null, "pull-" + reference.Split(':')[1], "once", token);
    var rejectedPull = await engine.RunActionAsync("", "pull",
        new Dictionary<string, string> { ["image"] = target, ["extra"] = "unexpected" },
        null, "reject-extra", "once", token);
    if (rejectedPull.State != OperationState.Failed || rejectedPull.ErrorCode != "IMAGE_PULL_NOT_CONFIRMED" ||
        rejectedPull.ResultJson != "" || (await engine.ListImagesAsync(token)).Any(row => row.RepoTags?.Contains(target) == true))
        throw new InvalidOperationException("Malformed pull changed the local image list or returned a receipt.");
    var pinned = "wd-guest-fixture@" + File.ReadAllText("/root/confirmed-digest").Trim();
    var download = await Pull(pinned);
    var digestReplay = await Pull(pinned);
    var pinnedId = (await engine.InspectImageAsync(pinned, false, token)).ID;
    if (download.State != OperationState.Succeeded || digestReplay.OperationId != download.OperationId ||
        digestReplay.State != download.State || download.ResultJson != digestReplay.ResultJson ||
        download.ResultJson != JsonSerializer.Serialize(new { imageId = pinnedId, target = pinned }) ||
        (await engine.ListImagesAsync(token)).Any(row => row.RepoTags?.Contains(target) == true))
        throw new InvalidOperationException("Digest pull changed a tag or did not replay the original receipt.");
    Console.WriteLine("Digest pull and replay without a tag verified.");
    var pulled = await Pull(target);
    var repeated = await Pull(target);
    var actual = (await engine.InspectImageAsync(target, false, token)).ID;
    if (pulled.State != OperationState.Succeeded || repeated.OperationId != pulled.OperationId ||
        repeated.State != pulled.State || actual == staleId || actual != pinnedId || repeated.ResultJson != pulled.ResultJson ||
        pulled.ResultJson != JsonSerializer.Serialize(new { imageId = actual, target }))
        throw new InvalidOperationException("Registry pull or replay failed: " + pulled.ErrorCode);
    var missing = await Pull(stale);
    if (missing.State != OperationState.Failed || missing.ResultJson != "" || missing.ErrorCode != "IMAGE_PULL_NOT_CONFIRMED" ||
        (await engine.InspectImageAsync(stale, false, token)).ID != staleId)
        throw new InvalidOperationException("Missing remote tag was not distinguished from a local image.");
    return;
}

if (args.Length != 4 || args.Distinct().Count() != 4 ||
    args.Any(id => !Regex.IsMatch(id, @"\Asha256:[0-9a-f]{64}\z")))
    throw new InvalidOperationException("Requires four distinct image IDs.");

var images = await engine.ListImagesAsync(default);
if (!images.Select(image => image.ID).Order().SequenceEqual(args.Order()))
    throw new InvalidOperationException("Unexpected initial inventory.");

var source = "image:" + args[3];
var label = new Dictionary<string, string> { ["target"] = "localtest:second" };
var plan = await engine.PlanAsync(source, "image-tag", label, default);
var tag = await engine.RunActionAsync(source, "image-tag", label, plan.PlanHash, "tag", "once", default);
if (tag.State != OperationState.Succeeded || (await engine.InspectImageAsync(label["target"], false, default)).ID != args[3])
    throw new InvalidOperationException("New tag was not verified: " + tag.ErrorCode);
var rejected = false;
try { await engine.PlanAsync("image:" + args[0], "image-tag", label, default); }
catch (InvalidOperationException error) when (error.Message == "The target tag is already in use.") { rejected = true; }
if (!rejected) throw new InvalidOperationException("Conflict was not rejected.");
Console.WriteLine("WD_TAG_VERIFIED");

var options = new Dictionary<string, string> { ["images"] = "true", ["volumes"] = "false" };
var cleanup = await engine.PlanAsync("", "prune", options, default);
if (!cleanup.Changes.Skip(1).SequenceEqual(new[] { args[0] }))
    throw new InvalidOperationException("Refusing cleanup: unexpected image selection.");
var result = await engine.RunActionAsync("", "prune", options, cleanup.PlanHash, "cleanup", "once", default);
var replay = await engine.RunActionAsync("", "prune", options, cleanup.PlanHash, "cleanup", "once", default);
if (result.State != OperationState.Succeeded || result.OperationId != replay.OperationId ||
    result.ResultJson != replay.ResultJson || result.ResultJson != JsonSerializer.Serialize(new { removed = new[] { args[0] } }))
    throw new InvalidOperationException("Unexpected cleanup receipt: " + result.ErrorCode);
if (!(await engine.ListImagesAsync(default)).Select(image => image.ID).Order().SequenceEqual(args.Skip(1).Order()))
    throw new InvalidOperationException("Final image inventory mismatch.");
Console.WriteLine("WD_RECEIPT_VERIFIED");
