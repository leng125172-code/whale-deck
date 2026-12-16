using WhaleDeck.Application.Services;
using WhaleDeck.Infrastructure.Secrets;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using WhaleDeck.Agent.Services;
using WhaleDeck.Infrastructure.Agent;
using WhaleDeck.Contracts.Agent.V1;
using WhaleDeck.Contracts.Applications;

if (args is not ["--local-docker"] || !OperatingSystem.IsLinux())
    throw new InvalidOperationException("Use --local-docker on a Linux QA host with the three pinned images loaded.");

var root = Directory.CreateTempSubdirectory("wd-example-");
var resource = new RegisteredResource("whaledeck.apps", "ManagedDirectory", "whaledeck-apps", "Managed",
    root.CreateSubdirectory("apps").FullName, ["install", "configure", "reinstall", "uninstall"]);
var registryPath = Path.Combine(root.FullName, "registry.json");
var bindingKey = Path.Combine(root.FullName, "test.key");
await File.WriteAllTextAsync(registryPath, JsonSerializer.Serialize(new[] { resource }));
await File.WriteAllBytesAsync(bindingKey, RandomNumberGenerator.GetBytes(32));
var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
{
    ["Agent:SocketPath"] = Path.Combine(root.FullName, "agent.sock"),
    ["Agent:AllowedPeerGid"] = File.ReadLines("/proc/self/status").Single(line =>
        line.StartsWith("Gid:", StringComparison.Ordinal)).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)[2],
    ["Agent:ComposeHome"] = root.FullName,
    ["Agent:ConfigurationPreflightDirectory"] = Path.Combine(root.FullName, "preflight"),
    ["Agent:ResourceRegistryFile"] = registryPath,
    ["Agent:PlanDirectory"] = Path.Combine(root.FullName, "plans"),
    ["Agent:OperationDirectory"] = Path.Combine(root.FullName, "operations"),
    ["Agent:MaintenanceStatusPath"] = Path.Combine(root.FullName, "status.json"),
    ["Agent:CapabilityKeyFile"] = bindingKey
}).Build();
var registry = new ResourceRegistry(config);
using var docker = new DockerEngine(registry, new OperationStore(config), new PlanStore(config));
var runner = new BoundedProcessRunner();
var executor = new ManagedActionExecutor(runner, docker);
var manager = new ApplicationConfigurationManager(registry, docker, runner, config);
using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(5) };
using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(5));
var ct = deadline.Token;
var owned = new Stack<string>();
var errors = new List<Exception>();
try
{
    await using var rpc = await ConfigurationRpc.StartAsync(config, registry, docker, runner, manager, executor, ct);
    using var gateway = new AgentGateway(config);
    var definitions = BundledApplications.All.Where(item => item.SiteExample is not null).ToArray();
    if (definitions.Length != 3) throw new InvalidOperationException("Unexpected example count.");
    foreach (var example in definitions)
    {
        var slug = "qa-" + example.Id + "-" + Guid.NewGuid().ToString("N")[..12];
        var directory = Path.Combine(resource.Path!, slug);
        using var occupied = new TcpListener(IPAddress.Loopback, 0);
        occupied.Start();
        var port = ((IPEndPoint)occupied.LocalEndpoint).Port;
        var input = new Dictionary<string, string>
        {
            ["slug"] = slug, ["catalogAppId"] = slug, ["templateId"] = example.TemplateId,
            ["templateVersion"] = example.Version, ["image"] = example.Image,
            ["ports"] = $"127.0.0.1:{port}:8080/tcp", ["environment"] = "BOX_CAPACITY=25",
            ["cpus"] = "0.75", ["memoryMb"] = "256", ["autoupdate"] = "false"
        };
        try
        {
            await executor.ExecuteAsync("Compose", resource, "install", input, ct);
            throw new InvalidOperationException("Occupied port was accepted.");
        }
        catch (InvalidOperationException error) when (error.Message.Contains("本机端口", StringComparison.Ordinal))
        {
            if (Directory.Exists(directory)) throw;
        }
        occupied.Stop();
        const string owner = "site-example-qa";
        var store = new MemoryOneTimeSecretStore();
        var assignment = input["environment"];
        if (!OperationInput.IsEnvironment(assignment)) throw new InvalidOperationException("Invalid test input.");
        var staged = await store.StoreEnvironmentAsync(owner, assignment, ct);
        input.Remove("environment");
        input["inputKind"] = "environment";
        input["inputTicket"] = staged.Token;
        var plan = await gateway.PlanAsync("applications", "install", "", input, ct);
        if (!plan.Changes.Any(line => line.Contains($"本机端口 {port}", StringComparison.Ordinal)) ||
            JsonSerializer.Serialize(plan).Contains(assignment, StringComparison.Ordinal))
            throw new InvalidOperationException("Unexpected site installation preview.");
        var (environment, next) = await OperationInput.TakeAsync(store, owner, "applications.install",
            input["inputKind"], staged.Token, ct);
        input["inputTicket"] = next.Token;
        input["environment"] = environment;
        owned.Push(slug);
        await ExecuteAndReplayAsync(gateway, "install", "", input, plan.PlanHash, ct);
        Console.WriteLine($"{example.Id} environment ticket, private RPC preview and execution PASS");
        await CheckAsync(port, 25);
        Console.WriteLine($"{example.Id} occupied port refusal, install and HTTP PASS");
        var id = "application:" + slug;
        var current = await manager.ReadAsync(id, ct);
        await ConfigurationRpc.VerifyAsync(gateway, current, ct);
        CheckSettings(current, port, 0.75, 256, port, 0.75, 256, true);
        using var other = new TcpListener(IPAddress.Loopback, 0);
        other.Start();
        var updatedPort = ((IPEndPoint)other.LocalEndpoint).Port;
        other.Stop();
        var patch = new
        {
            services = new { app = new { cpus = 0.5, memoryMb = 192, ports = new[] { $"127.0.0.1:{updatedPort}:8080/tcp" } } },
            environment = new { set = new { BOX_CAPACITY = "20" } }, apply = false
        };
        var request = new RegisteredActionRequest
        {
            Action = "configure", Resource = new ResourceReference { ResourceType = "applications", ResourceId = id },
            Parameters =
            {
                { "slug", slug }, { "expectedFingerprint", current.Fingerprint }, { "inputKind", "environment" },
                { "environment", JsonSerializer.Serialize(patch) }
            }
        };
        var preview = await gateway.PlanAsync("applications", "configure", id, request.Parameters, ct);
        string[] expectedChanges = [
            $"本机端口从 {port} 改为 {updatedPort}。", "CPU 上限从 0.75 核改为 0.5 核。",
            "内存上限从 256 MiB 改为 192 MiB。", "更新每箱件数，具体数值已隐藏。", "仅保存配置，运行中的服务保持不变"
        ];
        if (!preview.Changes.SequenceEqual(expectedChanges) || JsonSerializer.Serialize(preview).Contains("BOX_CAPACITY", StringComparison.Ordinal))
            throw new InvalidOperationException("Unexpected site settings preview.");
        await ExecuteAndReplayAsync(gateway, "configure", id, request.Parameters, preview.PlanHash, ct);
        await CheckAsync(port, 25);
        var pending = await manager.ReadAsync(id, ct);
        await ConfigurationRpc.VerifyAsync(gateway, pending, ct);
        CheckSettings(pending, updatedPort, 0.5, 192, port, 0.75, 256, false);
        if (pending.Fingerprint == current.Fingerprint) throw new InvalidOperationException("Stale configuration fingerprint.");
        Console.WriteLine($"{example.Id} saved separately from live settings PASS");

        request.Parameters["expectedFingerprint"] = pending.Fingerprint;
        request.Parameters["environment"] = """{"services":{},"apply":true}""";
        var redeploy = await gateway.PlanAsync("applications", "configure", id, request.Parameters, ct);
        if (!redeploy.Changes.SequenceEqual([
            $"使用已保存的配置。本机端口 {updatedPort}，CPU 上限 0.5 核，内存上限 192 MiB。", "保存配置并重部署服务"
        ])) throw new InvalidOperationException("Unexpected site redeployment preview.");
        Console.WriteLine($"{example.Id} save and redeploy previews over RPC PASS");
        await ExecuteAndReplayAsync(gateway, "configure", id, request.Parameters, redeploy.PlanHash, ct);
        Console.WriteLine($"{example.Id} install, save and redeploy acknowledgements and replays PASS");
        await CheckAsync(updatedPort, 20);
        CheckSettings(await manager.ReadAsync(id, ct), updatedPort, 0.5, 192, updatedPort, 0.5, 192, true);
        await executor.ExecuteAsync("Compose", resource, "reinstall", new Dictionary<string, string> { ["slug"] = slug }, ct);
        await CheckAsync(updatedPort, 20);
        CheckSettings(await manager.ReadAsync(id, ct), updatedPort, 0.5, 192, updatedPort, 0.5, 192, true);
        await ConfigurationRpc.VerifyAsync(gateway, await manager.ReadAsync(id, ct), ct);
        Console.WriteLine($"{example.Id} configure, reinstall, HTTP and private RPC PASS");
    }
}
finally
{
    File.Delete(bindingKey);
    foreach (var slug in owned)
    {
        try
        {
            if (File.Exists(Path.Combine(resource.Path!, slug, "manifest.json")))
                await executor.ExecuteAsync("Compose", resource, "uninstall",
                    new Dictionary<string, string> { ["slug"] = slug }, CancellationToken.None);
        }
        catch (Exception error) { errors.Add(error); }
    }
    if (errors.Count == 0) root.Delete(true);
}
if (errors.Count > 0) throw new AggregateException(errors);
Console.WriteLine("Agent example lifecycle and cleanup PASS");

async Task CheckAsync(int port, int capacity)
{
    var url = new Uri($"http://127.0.0.1:{port}/api/packing?pieces=125");
    using var response = JsonDocument.Parse(await http.GetStringAsync(url, ct));
    var result = response.RootElement;
    if (result.GetProperty("capacity").GetInt32() != capacity ||
        result.GetProperty("boxes").GetInt32() != (125 + capacity - 1) / capacity)
        throw new InvalidOperationException("The running application did not use its own settings.");
}

static void CheckSettings(ApplicationConfigurationResponse snapshot, int storedPort, double storedCpus, int storedMemory,
    int livePort, double liveCpus, int liveMemory, bool matches)
{
    var service = snapshot.Services.Single();
    if (service.Cpus != storedCpus || service.MemoryMb != storedMemory || service.MemoryLimitRounded || service.MemoryLimitUnresolved)
        throw new InvalidOperationException("Incorrect saved CPU or memory.");
    var example = snapshot.SiteExample;
    if (example is not { State: "Healthy", Running: { } running } ||
        example.HostPort != storedPort || running.HostPort != livePort || running.Cpus != liveCpus ||
        running.MemoryMb != liveMemory || running.MatchesSaved != matches)
        throw new InvalidOperationException($"Incorrect site settings. State {example?.State}, settings present {example?.Running is not null}.");
}

static async Task ExecuteAndReplayAsync(AgentGateway gateway, string action, string resourceId,
    IReadOnlyDictionary<string, string> input, string planHash, CancellationToken token)
{
    var job = Guid.NewGuid();
    var key = job.ToString("N");
    var accepted = await gateway.ExecuteAsync("applications", action, resourceId, input, planHash, job, key, token);
    var operation = accepted;
    while (operation.State is "Pending" or "Queued" or "Running" or "Accepted")
    {
        await Task.Delay(TimeSpan.FromMilliseconds(500), token);
        operation = await gateway.GetOperationAsync(operation.OperationId, token);
    }
    if (accepted is not { State: "Queued", Phase: "Queued", ProgressPercent: 0, ResultJson: null, ErrorCode: null })
        throw new InvalidOperationException("The initial reply must be the queued snapshot.");
    if (operation.State != "Succeeded" || operation.ResultJson?.Contains("BOX_CAPACITY", StringComparison.Ordinal) == true)
        throw new InvalidOperationException($"{action} state {operation.State} ({operation.ErrorCode}).");
    var replay = await gateway.ExecuteAsync("applications", action, resourceId, input, planHash, job, key, token);
    if (replay != operation || replay.OperationId != accepted.OperationId)
        throw new InvalidOperationException("Replaying the job did not return its original terminal result.");
}
