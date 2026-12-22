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

if (File.ReadAllText("/sys/class/dmi/id/product_serial").Trim() != "wd-disposable-image-qa" ||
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
    ["Agent:ImagePush:0:Repository"] = "127.0.0.1:5000/library/wd-guest-fixture",
    ["Agent:PlanDirectory"] = Path.Combine(folder.FullName, "plans"),
    ["Agent:OperationDirectory"] = Path.Combine(folder.FullName, "operations"),
    ["Agent:MaintenanceStatusPath"] = Path.Combine(folder.FullName, "maintenance/status.json")
}).Build();
using var engine = new DockerEngine(new ResourceRegistry(config), new OperationStore(config), new PlanStore(config), config);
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
    var pulled = await Pull(target);
    var repeated = await Pull(target);
    if (pulled.State != OperationState.Succeeded || repeated.OperationId != pulled.OperationId ||
        repeated.State != pulled.State || (await engine.InspectImageAsync(target, false, token)).ID == staleId)
        throw new InvalidOperationException("Registry pull or replay failed: " + pulled.ErrorCode);
    var missing = await Pull(stale);
    if (missing.State != OperationState.Failed || missing.ErrorCode != "IMAGE_PULL_NOT_CONFIRMED" ||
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
