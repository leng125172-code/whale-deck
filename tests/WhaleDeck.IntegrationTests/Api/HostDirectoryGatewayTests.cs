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
            await using var app = builder.Build();
            app.UseMiddleware<PeerCredentialGuard>();
            app.MapGrpcService<HostGrpcService>();
            await app.StartAsync();
            using var gateway = new AgentGateway(app.Configuration);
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
