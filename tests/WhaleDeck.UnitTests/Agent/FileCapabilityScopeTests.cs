using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using WhaleDeck.Agent.Services;
using WhaleDeck.Contracts.Agent.V1;
using WhaleDeck.Infrastructure.Agent;

namespace WhaleDeck.UnitTests.Agent;

public sealed class FileCapabilityScopeTests
{
    [Theory]
    [InlineData("current")]
    [InlineData("legacy")]
    [InlineData("missing")]
    [InlineData("timeout")]
    public async Task RootsUseOnlyFileCapabilitiesAndStillRequireSupport(string mode)
    {
        if (!OperatingSystem.IsLinux()) return;
        var directory = Directory.CreateTempSubdirectory("wd-fcap-");
        try
        {
            var socket = Path.Join(directory.FullName, "agent.sock");
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
            builder.Logging.ClearProviders();
            builder.Configuration["Agent:SocketPath"] = socket;
            builder.Configuration["Agent:CapabilityKeyFile"] = Path.Join(directory.FullName, "unused");
            builder.WebHost.ConfigureKestrel(options =>
                options.ListenUnixSocket(socket, listen => listen.Protocols = HttpProtocols.Http2));
            builder.Services.AddGrpc();
            builder.Services.AddSingleton<AgentGateway>();
            var site = new WebsiteProbe();
            var serverAgent = new AgentGrpcService(null!, site);
            var fixture = new Fixture(mode, serverAgent);
            var files = new Files();
            builder.Services.AddSingleton(fixture);
            builder.Services.AddSingleton(files);
            await using var server = builder.Build();
            server.MapGrpcService<Fixture>();
            server.MapGrpcService<Files>();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            await server.StartAsync(timeout.Token);
            var client = server.Services.GetRequiredService<AgentGateway>();
            if (mode is "missing" or "timeout")
            {
                var error = await Assert.ThrowsAsync<RpcException>(() => client.RootsAsync(timeout.Token));
                Assert.Equal(mode == "missing" ? StatusCode.Unimplemented : StatusCode.DeadlineExceeded, error.StatusCode);
                Assert.Equal(0, files.Calls);
            }
            else
            {
                Assert.Equal("demo", Assert.Single(await client.RootsAsync(timeout.Token)).Id);
                Assert.Equal(1, files.Calls);
            }
            Assert.Equal(0, site.Reads);
            Assert.True(fixture.Scoped);
            if (mode == "current")
            {
                Assert.All(fixture.Names, name => Assert.StartsWith("files.", name));
                Assert.Contains("files.hdd-versions", fixture.Names);
                var complete = await client.GetCapabilitiesAsync(timeout.Token);
                Assert.Contains("docker.read", complete.Capabilities);
                Assert.Equal(1, site.Reads);
            }
            await server.StopAsync(timeout.Token);
        }
        finally { directory.Delete(recursive: true); }
    }

    public sealed class WebsiteProbe : IWebsitePublicationHostResolver
    {
        public int Reads { get; private set; }
        public WebsitePublicationRpcHost? CurrentHost { get { Reads++; return null; } }
    }

    public sealed class Fixture(string mode, AgentGrpcService agent) : AgentService.AgentServiceBase
    {
        public string[] Names { get; private set; } = [];
        public bool Scoped { get; private set; }

        public override async Task<CapabilitiesResponse> GetCapabilities(Empty request, ServerCallContext context)
        {
            Scoped = context.RequestHeaders.GetValue("x-whaledeck-capability-scope") == "files";
            if (mode == "timeout") await Task.Delay(Timeout.InfiniteTimeSpan, context.CancellationToken);
            if (mode == "missing") return new CapabilitiesResponse { ProtocolMajor = 1 };
            if (mode == "legacy") return new CapabilitiesResponse
                { ProtocolMajor = 1, Capabilities = { "files.staged-publication", "docker.read" } };
            var result = await agent.GetCapabilities(request, context);
            Names = result.Capabilities.ToArray();
            return result;
        }
    }

    public sealed class Files : FileTransferService.FileTransferServiceBase
    {
        public int Calls { get; private set; }
        public override Task<FileRoots> ListRoots(Empty request, ServerCallContext context)
        {
            Calls++;
            return Task.FromResult(new FileRoots { Roots = { new FileRoot { Id = "demo", Name = "Demo" } } });
        }
    }
}
