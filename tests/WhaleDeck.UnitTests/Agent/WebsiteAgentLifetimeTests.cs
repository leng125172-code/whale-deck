using Grpc.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using WhaleDeck.Application.Sites;
using WhaleDeck.Contracts.Agent.V1;
using WhaleDeck.Infrastructure;
using WhaleDeck.Infrastructure.Agent;

namespace WhaleDeck.UnitTests.Agent;

public sealed class WebsiteAgentLifetimeTests
{
    [Theory]
    [InlineData(typeof(IWebsiteTrafficGateway))]
    [InlineData(typeof(IWebsiteHomepageGateway))]
    public async Task CompletingWebsiteRequestKeepsSharedAgentAvailable(Type gatewayType)
    {
        var directory = Directory.CreateTempSubdirectory("wd-website-rpc-");
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
            var socket = Path.Combine(directory.FullName, "agent.sock");
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
            builder.Logging.ClearProviders();
            builder.Configuration["Agent:SocketPath"] = socket;
            builder.Configuration["Agent:CapabilityKeyFile"] = Path.Combine(directory.FullName, "unused");
            builder.WebHost.ConfigureKestrel(options =>
                options.ListenUnixSocket(socket, listen => listen.Protocols = HttpProtocols.Http2));
            builder.Services.AddGrpc();
            builder.Services.AddSingleton<AgentGateway>();
            builder.Services.AddWebsiteManagement(builder.Configuration);
            await using var server = builder.Build();
            server.MapGrpcService<Capabilities>();
            await server.StartAsync(timeout.Token);

            var agent = server.Services.GetRequiredService<AgentGateway>();
            await using var concurrent = server.Services.CreateAsyncScope();
            var shared = concurrent.ServiceProvider.GetRequiredService<IWebsitePublicationPolicySource>();
            Assert.Same(agent, shared);
            for (var i = 0; i < 2; i++)
            {
                await using var request = server.Services.CreateAsyncScope();
                Assert.Same(agent, request.ServiceProvider.GetRequiredService(gatewayType));
                Assert.Equal("fixture", (await agent.GetCapabilitiesAsync(timeout.Token)).AgentVersion);
            }
            Assert.Equal("fixture", (await agent.GetCapabilitiesAsync(timeout.Token)).AgentVersion);
            await server.StopAsync(timeout.Token);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    public sealed class Capabilities : AgentService.AgentServiceBase
    {
        public override Task<CapabilitiesResponse> GetCapabilities(Google.Protobuf.WellKnownTypes.Empty request, ServerCallContext context) =>
            Task.FromResult(new CapabilitiesResponse { AgentVersion = "fixture", ProtocolMajor = 1 });
    }
}
