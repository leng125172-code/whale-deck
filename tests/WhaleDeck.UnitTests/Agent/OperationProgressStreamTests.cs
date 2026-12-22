using Grpc.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using WhaleDeck.Agent.Services;
using WhaleDeck.Contracts.Agent.V1;

namespace WhaleDeck.UnitTests.Agent;

public sealed class OperationProgressStreamTests
{
    [Fact]
    public async Task StreamsChangesWithinRunningStateAndClosesAtCompletion()
    {
        var folder = Directory.CreateTempSubdirectory("wd-progress-stream-");
        try
        {
            var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Agent:OperationDirectory"] = folder.FullName,
                ["Agent:MaintenanceStatusPath"] = Path.Combine(folder.FullName, "maintenance", "status.json")
            }).Build();
            var store = new OperationStore(config);
            var service = new OperationGrpcService(store, new OperationCoordinator(store, NullLogger<OperationCoordinator>.Instance));
            var job = store.Create("Building");
            job.State = OperationState.Running;
            job.ProgressPercent = 30;
            store.Save(job);
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var writer = new Writer(store, job);
            await service.WatchOperation(new OperationRequest { OperationId = job.OperationId }, writer, new Context(deadline.Token));
            Assert.Equal(["Running:Building:30", "Running:BuildStep:RUN:2/2:30",
                "Running:BuildStep:RUN:2/2:40", "Succeeded:Completed:100"], writer.Updates);
        }
        finally { folder.Delete(true); }
    }

    private sealed class Writer(OperationStore store, OperationHandle job) : IServerStreamWriter<OperationHandle>
    {
        public List<string> Updates { get; } = [];
        public WriteOptions? WriteOptions { get; set; }
        public Task WriteAsync(OperationHandle message)
        {
            Updates.Add($"{message.State}:{message.Phase}:{message.ProgressPercent}");
            switch (Updates.Count)
            {
                case 1: job.Phase = "BuildStep:RUN:2/2"; break;
                case 2: job.ProgressPercent = 40; break;
                case 3:
                    job.State = OperationState.Succeeded;
                    job.Phase = "Completed";
                    job.ProgressPercent = 100;
                    break;
                default: return Task.CompletedTask;
            }
            store.Save(job);
            return Task.CompletedTask;
        }
    }

    private sealed class Context(CancellationToken token) : ServerCallContext
    {
        protected override string MethodCore => "/whaledeck.agent.v1.OperationService/WatchOperation";
        protected override string HostCore => "localhost";
        protected override string PeerCore => "unix";
        protected override DateTime DeadlineCore => DateTime.UtcNow.AddSeconds(15);
        protected override Metadata RequestHeadersCore => [];
        protected override CancellationToken CancellationTokenCore => token;
        protected override Metadata ResponseTrailersCore => [];
        protected override Status StatusCore { get; set; }
        protected override WriteOptions? WriteOptionsCore { get; set; }
        protected override AuthContext AuthContextCore => null!;
        protected override ContextPropagationToken CreatePropagationTokenCore(ContextPropagationOptions? options) => throw new NotSupportedException();
        protected override Task WriteResponseHeadersAsyncCore(Metadata responseHeaders) => Task.CompletedTask;
    }
}
