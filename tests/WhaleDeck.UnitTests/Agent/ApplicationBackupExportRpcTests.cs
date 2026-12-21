using System.Buffers.Binary;
using System.Security.Cryptography;
using Grpc.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using WhaleDeck.Agent.Services;
using WhaleDeck.Application.Abstractions;
using WhaleDeck.Application.Models;
using WhaleDeck.Contracts.Agent.V1;
using WhaleDeck.Infrastructure.Agent;

namespace WhaleDeck.UnitTests.Agent;

public sealed class ApplicationBackupExportRpcTests
{
    private static readonly string[] ExpectedKinds = ["metadata", "chunk", "chunk", "end"];

    [Fact]
    public async Task UnixSocketChecksSignatureBeforeReadingAndStreamsTheExactBundle()
    {
        var directory = Directory.CreateTempSubdirectory("wd-export-");
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(1));
            var token = timeout.Token;
            var socket = Path.Combine(directory.FullName, "agent.sock");
            var key = Path.Combine(directory.FullName, "key");
            var other = Path.Combine(directory.FullName, "other");
            await File.WriteAllBytesAsync(key, RandomNumberGenerator.GetBytes(32), token);
            await File.WriteAllBytesAsync(other, RandomNumberGenerator.GetBytes(32), token);
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
            builder.Logging.ClearProviders();
            builder.Configuration["Agent:CapabilityKeyFile"] = key;
            builder.WebHost.ConfigureKestrel(options => options.ListenUnixSocket(socket, l => l.Protocols = HttpProtocols.Http2));
            builder.Services.AddGrpc(options => options.Interceptors.Add<CapabilityInterceptor>());
            builder.Services.AddSingleton<CapabilityValidator>();
            builder.Services.AddSingleton(new AgentGrpcService(null!)); // Only GetCapabilities runs.
            builder.Services.AddSingleton<Receiver>();
            await using var server = builder.Build();
            server.MapGrpcService<AgentGrpcService>();
            server.MapGrpcService<Receiver>();
            await server.StartAsync(token);
            var receiver = server.Services.GetRequiredService<Receiver>();
            var actor = new TerminalActor("fixture", "fixture", [], new string('A', 64), "download", null);
            var backup = new ApplicationBackupExport(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "demo", new string('a', 64), 39000);
            async Task<List<FileDownloadPart>> Read(string keyPath)
            {
                using var gateway = new AgentGateway(new ConfigurationBuilder().AddInMemoryCollection(
                    new Dictionary<string, string?> { ["Agent:SocketPath"] = socket, ["Agent:CapabilityKeyFile"] = keyPath }).Build());
                var parts = new List<FileDownloadPart>();
                await foreach (var part in gateway.ExportAsync(actor, backup, token)) parts.Add(part);
                return parts;
            }

            var rejected = await Assert.ThrowsAsync<RpcException>(() => Read(other));
            Assert.Equal(StatusCode.PermissionDenied, rejected.StatusCode);
            Assert.Null(receiver.Request);
            var frames = await Read(key);
            Assert.Equal(backup.Id.ToString("N"), receiver.Request?.RecordId);
            Assert.Equal(backup.JobId.ToString("N") + ".tar", frames[0].Metadata?.Name);
            Assert.Equal(backup.Checksum, frames[0].Metadata?.Version);
            Assert.Equal(ExpectedKinds, frames.Select(f => f.Kind));
            var bytes = frames.SelectMany(f => f.Data.ToArray()).ToArray();
            Assert.Equal(receiver.Bundle, bytes);
            Assert.Equal(Convert.ToHexString(SHA256.HashData(bytes)), frames[^1].Sha256);
            await server.StopAsync(token);
        }
        finally { directory.Delete(true); }
    }

    // Substitute only the privileged command's pipe. Use production framing and interceptor.
    public sealed class Receiver : ApplicationBackupExportService.ApplicationBackupExportServiceBase
    {
        public ApplicationBackupExportRequest? Request { get; private set; }
        public byte[] Bundle { get; } = RandomNumberGenerator.GetBytes(40960);

        public override async Task Download(ApplicationBackupExportRequest request,
            IServerStreamWriter<FileDownloadFrame> responseStream, ServerCallContext context)
        {
            Request = request;
            var data = new byte[8 + Bundle.Length];
            BinaryPrimitives.WriteInt64BigEndian(data, Bundle.Length);
            Bundle.CopyTo(data, 8);
            using var source = new MemoryStream(data);
            var end = await ApplicationBackupExportGrpcService.SendAsync(request, source, responseStream, context.CancellationToken);
            await responseStream.WriteAsync(end, context.CancellationToken);
        }
    }
}
