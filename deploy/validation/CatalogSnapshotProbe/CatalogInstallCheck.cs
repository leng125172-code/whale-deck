using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using WhaleDeck.Agent.Services;
using WhaleDeck.Application.Abstractions;
using WhaleDeck.Infrastructure;
using WhaleDeck.Infrastructure.Agent;
using WhaleDeck.Infrastructure.Catalog;

internal static class CatalogInstallCheck
{
    private const string Expected = "sha256:df221db836e1754089190208cee7eeda94f233197056426eda74a43ab1abeac2";

    public static async Task RunAsync(ICatalogProvider provider, CancellationToken ct)
    {
        var root = Directory.CreateTempSubdirectory("wd-tags-");
        var key = Path.Combine(root.FullName, "test.key");
        try
        {
            await File.WriteAllBytesAsync(key, RandomNumberGenerator.GetBytes(32), ct);
            await VerifyAsync(root, key, provider, ct);
        }
        finally
        {
            File.Delete(key);
            root.Delete(true);
        }
    }

    private static async Task VerifyAsync(DirectoryInfo root, string key, ICatalogProvider provider, CancellationToken token)
    {
        var resource = new RegisteredResource("whaledeck.apps", "ManagedDirectory", "whaledeck-apps", "Managed",
            root.CreateSubdirectory("apps").FullName, ["install", "uninstall"]);
        var registry = Path.Combine(root.FullName, "registry.json");
        await File.WriteAllTextAsync(registry, JsonSerializer.Serialize(new[] { resource }), token);
        var socket = Path.Combine(root.FullName, "agent.sock");
        var builder = WebApplication.CreateSlimBuilder();
        builder.Configuration.Sources.Clear();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Agent:SocketPath"] = socket, ["Agent:CapabilityKeyFile"] = key,
            ["Agent:AllowedPeerGid"] = File.ReadLines("/proc/self/status").Single(line =>
                line.StartsWith("Gid:", StringComparison.Ordinal)).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)[2],
            ["Agent:ResourceRegistryFile"] = registry, ["Agent:ComposeHome"] = root.FullName,
            ["Agent:PlanDirectory"] = Path.Combine(root.FullName, "plans"),
            ["Agent:OperationDirectory"] = Path.Combine(root.FullName, "operations"),
            ["Agent:MaintenanceStatusPath"] = Path.Combine(root.FullName, "status.json")
        });
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options => options.ListenUnixSocket(socket, listen => listen.Protocols = HttpProtocols.Http2));
        builder.Services.AddGrpc(options =>
        {
            options.Interceptors.Add<CapabilityInterceptor>();
            options.Interceptors.Add<AgentErrorInterceptor>();
        });
        builder.Services.AddSingleton<PeerCredentialPolicy>();
        builder.Services.AddSingleton<CapabilityValidator>();
        builder.Services.AddSingleton<OperationStore>();
        builder.Services.AddSingleton<PlanStore>();
        builder.Services.AddSingleton<ResourceRegistry>();
        builder.Services.AddSingleton<DockerEngine>();
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddSingleton<IContainerUsageSource>(services => services.GetRequiredService<DockerEngine>());
        builder.Services.AddSingleton<ContainerUsageStore>();
        builder.Services.AddSingleton<DockerEventBuffer>();
        builder.Services.AddSingleton<BoundedProcessRunner>();
        builder.Services.AddCatalogTagClient().AddHttpMessageHandler(() => new HubResponseCheck());
        await using var app = builder.Build();
        app.UseMiddleware<PeerCredentialGuard>();
        app.MapGrpcService<DockerGrpcService>();
        await app.StartAsync(token);
        using var gateway = new AgentGateway(app.Configuration);
        var tags = new CatalogVersions(provider, gateway, app.Services.GetRequiredService<IHttpClientFactory>());
        var nginx = (await provider.GetPopularAsync(token)).Applications.Single(row => row.Image == "library/nginx");
        var remote = await tags.ListAsync(nginx.Id, nginx.Image, "hub", 1, "alpine", token);
        var hasRemoteTags = remote is { Status: "ok", Tags.Count: > 0 } &&
            remote.Tags.All(t => t.Contains("alpine", StringComparison.Ordinal));
        if (hasRemoteTags) Console.WriteLine($"Linux amd64 Docker Hub tag search PASS ({remote!.Tags.Count} results on page one)");
        else Console.WriteLine($"Docker Hub tag lookup failed ({remote?.Status}).");
        var local = await tags.ListAsync(nginx.Id, nginx.Image, "local", 1, "alpine", token);
        if (local is not { Status: "ok" } || !local.Tags.Contains("alpine"))
            throw new InvalidOperationException("Expected the local nginx:alpine test image.");
        var image = nginx.Image + ":" + local.Tags.Single(t => t == "alpine");
        var docker = app.Services.GetRequiredService<DockerEngine>();
        var metadata = await docker.InspectImageAsync(image, false, token);
        if (metadata.ID != Expected) throw new InvalidOperationException("Test image did not match the pinned local ID.");
        Console.WriteLine("Local tags via private Agent RPC and pinned image ID PASS");
        var executor = new ManagedActionExecutor(app.Services.GetRequiredService<BoundedProcessRunner>(), docker);
        var slug = "qa-tags-" + Guid.NewGuid().ToString("N")[..12];
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        var manifest = Path.Combine(resource.Path!, slug, "manifest.json");
        try
        {
            var result = await executor.ExecuteAsync("Compose", resource, "install", new Dictionary<string, string>
            {
                ["slug"] = slug, ["catalogAppId"] = slug, ["templateId"] = nginx.TemplateId,
                ["templateVersion"] = nginx.TemplateVersion, ["image"] = image, ["ports"] = $"127.0.0.1:{port}:80/tcp"
            }, token);
            using var receipt = JsonDocument.Parse(result!);
            using var installed = JsonDocument.Parse(await File.ReadAllTextAsync(manifest, token));
            if (receipt.RootElement.GetProperty("imageId").GetString() != Expected ||
                installed.RootElement.GetProperty("image").GetString() != image)
                throw new InvalidOperationException("Install receipt does not match the selected image.");
            var running = await docker.InspectContainerAsync("whaledeck-app-" + slug, token);
            var host = running.HostConfig;
            if (!running.State.Running || running.Image != Expected || running.Config.User != "101:101" ||
                !host.ReadonlyRootfs || host.Privileged || !host.CapDrop.Contains("ALL") ||
                !host.SecurityOpt.Contains("no-new-privileges:true") ||
                !host.Tmpfs.ContainsKey("/var/cache/nginx") || !host.Tmpfs.ContainsKey("/run"))
                throw new InvalidOperationException("Unexpected Nginx runtime configuration.");
            Console.WriteLine("Live image, user, read-only root, temporary directories and capabilities PASS");
            using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false })
                { Timeout = TimeSpan.FromSeconds(3) };
            for (var attempt = 0; attempt < 12; attempt++)
            {
                try
                {
                    var html = await http.GetStringAsync(new Uri($"http://127.0.0.1:{port}/"), token);
                    if (html.Contains("Welcome to nginx!", StringComparison.Ordinal))
                    {
                        Console.WriteLine("Selected tag, installed manifest, Docker image ID and HTTP PASS");
                        if (!hasRemoteTags)
                            throw new InvalidOperationException("Public tag query failed.");
                        return;
                    }
                }
                catch (HttpRequestException) { }
                await Task.Delay(TimeSpan.FromSeconds(1), token);
            }
            throw new InvalidOperationException("Test container did not serve its default page.");
        }
        finally
        {
            if (File.Exists(manifest))
                await executor.ExecuteAsync("Compose", resource, "uninstall",
                    new Dictionary<string, string> { ["slug"] = slug }, CancellationToken.None);
        }
    }

    private sealed class HubResponseCheck : DelegatingHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            try
            {
                var response = await base.SendAsync(request, ct);
                Console.WriteLine($"Hub status {(int)response.StatusCode}");
                return response;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Hub client error {ex.GetType().Name} {ex.InnerException?.GetType().Name}");
                throw;
            }
        }
    }
}
