using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using WhaleDeck.Agent.Services;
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
        owned.Push(slug);
        await executor.ExecuteAsync("Compose", resource, "install", input, ct);
        await CheckAsync(port, 25);
        Console.WriteLine($"{example.Id} occupied port refusal, install and HTTP PASS");
        var id = "application:" + slug;
        var current = await manager.ReadAsync(id, ct);
        var request = new RegisteredActionRequest
        {
            Action = "configure", Resource = new ResourceReference { ResourceType = "applications", ResourceId = id },
            Parameters =
            {
                { "slug", slug }, { "expectedFingerprint", current.Fingerprint }, { "inputKind", "environment" },
                { "environment", """{"services":{"app":{"cpus":0.5,"memoryMb":192}},"environment":{"set":{"BOX_CAPACITY":"20"}},"apply":true}""" }
            }
        };
        var approved = await manager.PreviewAsync(request, ct);
        await manager.ExecuteAsync(request, approved, ct);
        await CheckAsync(port, 20);
        await executor.ExecuteAsync("Compose", resource, "reinstall", new Dictionary<string, string> { ["slug"] = slug }, ct);
        await CheckAsync(port, 20);
        Console.WriteLine($"{example.Id} configure, reinstall and HTTP PASS");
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
