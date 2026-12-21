using System.Security.Cryptography;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using WhaleDeck.Application.Models;
using WhaleDeck.Application.Sites;
using WhaleDeck.Contracts;
using WhaleDeck.Infrastructure.Agent;
using Rpc = WhaleDeck.Contracts.Agent.V1;

namespace WhaleDeck.IntegrationTests.Api;

public sealed class TrafficGatewayTests
{
    private sealed class Readiness : Rpc.AgentService.AgentServiceBase
    {
        public DateTime Deadline { get; private set; }
        public int DelayMs { get; set; } = 5400;
        public bool Advertise { get; set; } = true;

        public override async Task<Rpc.CapabilitiesResponse> GetCapabilities(Empty request, ServerCallContext context)
        {
            Deadline = context.Deadline;
            var caps = new Rpc.CapabilitiesResponse { ProtocolMajor = 1, ProtocolMinor = WebsiteTrafficBinding.ProtocolMinor };
            caps.Capabilities.Add(WebsitePublicationBinding.Capability);
            if (Advertise)
            {
                await Task.Delay(DelayMs, context.CancellationToken);
                caps.Capabilities.Add(WebsiteTrafficBinding.Capability);
            }
            return caps;
        }
    }

    private sealed class Traffic : Rpc.WebsitePublicationService.WebsitePublicationServiceBase
    {
        public DateTime Deadline { get; private set; }
        public int Calls { get; private set; }

        public override Task<Rpc.WebsiteTrafficReply> ReadTraffic(Rpc.WebsiteTrafficQuery request, ServerCallContext context)
        {
            Calls++;
            Deadline = context.Deadline;
            if (Calls == 2) throw new RpcException(new Status(StatusCode.Unavailable, "offline"));
            if (Calls == 3) return Task.FromResult(new Rpc.WebsiteTrafficReply());
            return Task.FromResult(new Rpc.WebsiteTrafficReply { RequestBodySha256 = WebsitePublicationBinding.Hash(request) });
        }
    }

    [Theory]
    [InlineData(0, 15000)]
    [InlineData(5000, 20000)]
    [InlineData(5400, 20000)]
    [InlineData(7999, 20000)]
    public void ReadDeadlineNeverExtendsTheOverallBudget(int readyMs, int deadlineMs)
    {
        var start = DateTime.UnixEpoch;
        Assert.Equal(start.AddMilliseconds(deadlineMs), AgentGateway.TrafficReadDeadline(start, start.AddMilliseconds(readyMs)));
    }

    [Fact]
    public async Task SlowReadinessSharesDeadlineAndMissingCapabilityStillBlocksReads()
    {
        if (!OperatingSystem.IsLinux()) return;
        var folder = Directory.CreateTempSubdirectory("wd-traffic-");
        try
        {
            var key = Path.Combine(folder.FullName, "key");
            await File.WriteAllBytesAsync(key, RandomNumberGenerator.GetBytes(32));
            var socket = Path.Combine(folder.FullName, "agent.sock");
            var builder = WebApplication.CreateBuilder();
            builder.Logging.ClearProviders();
            builder.Configuration["Agent:SocketPath"] = socket;
            builder.Configuration["Agent:CapabilityKeyFile"] = key;
            builder.WebHost.ConfigureKestrel(k => k.ListenUnixSocket(socket, l => l.Protocols = HttpProtocols.Http2));
            var readiness = new Readiness();
            var traffic = new Traffic();
            builder.Services.AddGrpc();
            builder.Services.AddSingleton(readiness);
            builder.Services.AddSingleton(traffic);
            await using var app = builder.Build();
            app.MapGrpcService<Readiness>();
            app.MapGrpcService<Traffic>();
            await app.StartAsync();
            using var gateway = new AgentGateway(app.Configuration);
            TerminalActor actor = new("owner", null, [], new string('A', 64), "traffic", null);
            WebsiteTrafficScope scope = new(Guid.NewGuid(), new('a', 64), new('b', 64), 1, 2, new('c', 64));
            var start = DateTime.UtcNow;
            Assert.Empty(await gateway.ReadAsync(actor, scope, default));
            Assert.InRange(readiness.Deadline - start, TimeSpan.FromSeconds(7), TimeSpan.FromSeconds(10));
            // gRPC transmits remaining time, so transport and server scheduling affect observed deadlines.
            Assert.InRange(traffic.Deadline - start, TimeSpan.FromSeconds(19), TimeSpan.FromSeconds(22));
            readiness.Advertise = false;
            var error = await Assert.ThrowsAsync<RpcException>(() => gateway.ReadAsync(actor, scope, default));
            Assert.Equal(StatusCode.Unimplemented, error.StatusCode);
            Assert.Equal("CapabilityCheck", error.Data["WebsitePolicyStage"]);
            Assert.Equal(1, traffic.Calls);

            readiness.DelayMs = 0;
            readiness.Advertise = true;
            var unavailable = await Assert.ThrowsAsync<RpcException>(() => gateway.ReadAsync(actor, scope, default));
            Assert.Equal(StatusCode.Unavailable, unavailable.StatusCode);
            Assert.Equal("ReadTraffic", unavailable.Data["WebsitePolicyStage"]);
            var invalid = await Assert.ThrowsAsync<RpcException>(() => gateway.ReadAsync(actor, scope, default));
            Assert.Equal(StatusCode.DataLoss, invalid.StatusCode);
            Assert.Equal("TrafficReceipt", invalid.Data["WebsitePolicyStage"]);
            Assert.Equal(3, traffic.Calls);
        }
        finally { folder.Delete(true); }
    }
}
