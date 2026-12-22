using System.Security.Cryptography;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using WhaleDeck.Agent.Services;
using WhaleDeck.Infrastructure.Agent;

namespace WhaleDeck.IntegrationTests.Api;

public sealed class HostDirectoryGatewayTests
{
    [Fact]
    public async Task ScanViaSignedLocalAgentReturnsOnlyProtectedDirectoryGroups()
    {
        if (!OperatingSystem.IsLinux()) return;
        var folder = Directory.CreateTempSubdirectory("wd-usage-rpc-");
        try
        {
            var key = Path.Join(folder.FullName, "key");
            await File.WriteAllBytesAsync(key, RandomNumberGenerator.GetBytes(32));
            var socket = Path.Join(folder.FullName, "agent.sock");
            var builder = WebApplication.CreateBuilder();
            builder.Logging.ClearProviders();
            builder.Configuration["Agent:SocketPath"] = socket;
            builder.Configuration["Agent:CapabilityKeyFile"] = key;
            builder.Configuration["Agent:AllowedPeerGid"] = File.ReadLines("/proc/self/status")
                .Single(line => line.StartsWith("Gid:", StringComparison.Ordinal)).Split('\t')[2];
            builder.WebHost.ConfigureKestrel(k => k.ListenUnixSocket(socket, l => l.Protocols = HttpProtocols.Http2));
            builder.Services.AddSingleton<PeerCredentialPolicy>();
            builder.Services.AddSingleton<CapabilityValidator>();
            builder.Services.AddGrpc(options =>
            {
                options.Interceptors.Add<CapabilityInterceptor>();
                options.Interceptors.Add<AgentErrorInterceptor>();
            });
            builder.Services.AddSingleton(new HostGrpcService(new(), null!, new(), null!));
            var checkDocker = Environment.GetEnvironmentVariable("WHALEDECK_TEST_DOCKER_USAGE") == "1";
            var checkImages = Environment.GetEnvironmentVariable("WHALEDECK_TEST_DOCKER_DETAILS") == "1";
            builder.Configuration["Agent:ResourceRegistryFile"] = Path.Join(folder.FullName, "registry.json");
            builder.Configuration["Agent:OperationDirectory"] = Path.Join(folder.FullName, "operations");
            builder.Configuration["Agent:PlanDirectory"] = Path.Join(folder.FullName, "plans");
            builder.Configuration["Agent:MaintenanceStatusPath"] = Path.Join(folder.FullName, "maintenance/status.json");
            var registry = new ResourceRegistry(builder.Configuration);
            using var docker = checkDocker || checkImages ? new DockerEngine(registry, new(builder.Configuration), new(builder.Configuration)) : null;
            if (docker != null)
                builder.Services.AddSingleton(new DockerGrpcService(new(), new(), docker, null!, registry, new(), null!));
            await using var app = builder.Build();
            app.UseMiddleware<PeerCredentialGuard>();
            app.MapGrpcService<HostGrpcService>();
            if (docker != null) app.MapGrpcService<DockerGrpcService>();
            await app.StartAsync();
            using var gateway = new AgentGateway(app.Configuration);
            if (checkImages)
            {
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(135));
                var containers = await gateway.ListContainersAsync(true, deadline.Token);
                var installed = await gateway.ListResourcesAsync("images", deadline.Token);
                var used = installed.First(row => containers.Any(item => item.ImageId == row.Version));
                var details = await gateway.GetLocalImageDetailsAsync(used.Id, deadline.Token);
                await LocalImageDetailsHttp.CheckAsync(gateway, details, deadline.Token);
                Assert.Equal(used.Version, details.ImageId);
                Assert.NotEmpty(details.Architecture);
                Assert.NotEmpty(details.OperatingSystem);
                Assert.Equal(containers.Where(item => item.ImageId == used.Version).Select(item => item.Id).Order(StringComparer.Ordinal),
                    details.Containers.Select(item => item.Id));
                Assert.All(used.Attributes["tags"].Split(',', StringSplitOptions.RemoveEmptyEntries), tag => Assert.Contains(tag, details.Tags));
                Assert.All(used.Attributes["digests"].Split(',', StringSplitOptions.RemoveEmptyEntries), digest => Assert.Contains(digest, details.RepoDigests));
            }
            if (checkDocker)
            {
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(135));
                var cache = await gateway.ListResourcesAsync("build-cache-usage", deadline.Token);
                while (cache.Any(row => row.State == "Running"))
                {
                    await Task.Delay(1000, deadline.Token);
                    cache = await gateway.ListResourcesAsync("build-cache-usage", deadline.Token);
                }
                var cacheRow = Assert.Single(cache);
                Assert.True(cacheRow.IsProtected);
                Assert.Equal("Complete", cacheRow.State);
                Assert.True(cacheRow.Attributes.ContainsKey("idle7Bytes"));
                Assert.True(cacheRow.Attributes.ContainsKey("idle30Count"));
                Assert.True(cacheRow.Attributes.ContainsKey("sampledAt"));
                deadline.CancelAfter(TimeSpan.FromSeconds(135));
                var usage = await gateway.ListResourcesAsync("host-docker-usage", deadline.Token);
                while (usage.Any(row => row.State == "Running"))
                {
                    await Task.Delay(1000, deadline.Token);
                    usage = await gateway.ListResourcesAsync("host-docker-usage", deadline.Token);
                }
                Assert.Collection(usage, row => Assert.Equal("images", row.Name), row => Assert.Equal("build-cache", row.Name));
                Assert.All(usage, row =>
                {
                    Assert.True(row.IsProtected);
                    Assert.Equal("Complete", row.State);
                    Assert.True(row.Attributes.ContainsKey("sampledAt"));
                    Assert.True(row.Attributes.ContainsKey("sizeBytes"));
                });
            }
            var rows = await gateway.ListResourcesAsync("host-storage-directories", default);
            Assert.InRange(rows.Count, 2, 18);
            Assert.Collection(rows.Where(row => row.Type == "StorageRoot"),
                row => Assert.Equal("/var/log", row.Name), row => Assert.Equal("/var/cache", row.Name));
            Assert.All(rows, row =>
            {
                Assert.True(row.IsProtected);
                if (row.Type == "StorageDirectory")
                {
                    Assert.Equal(Path.GetDirectoryName(row.Name), row.Attributes["root"]);
                    Assert.True(row.Attributes["root"] is "/var/log" or "/var/cache");
                }
                Assert.Equal(row.State != "Unavailable", row.Attributes.ContainsKey("allocatedBytes"));
            });
        }
        finally { folder.Delete(true); }
    }
}
