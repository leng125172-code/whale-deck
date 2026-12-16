using Google.Protobuf;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using WhaleDeck.Agent.Services;
using WhaleDeck.Contracts.Agent.V1;

namespace WhaleDeck.UnitTests.Agent;

public sealed class OperationSnapshotTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("wd-operation-");
    private readonly IConfiguration configuration;

    public OperationSnapshotTests()
    {
        configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Agent:OperationDirectory"] = Path.Combine(root.FullName, "operations"),
            ["Agent:MaintenanceStatusPath"] = Path.Combine(root.FullName, "status.json")
        }).Build();
    }

    public void Dispose() => root.Delete(true);

    [Fact]
    public void RepliesCannotChangeBetweenProtobufSizingAndWriting()
    {
        var store = new OperationStore(configuration);
        var work = store.GetOrCreate("install", "Queued", out _);
        var current = store.Get(work.OperationId)!;
        var duplicate = store.GetOrCreate("install", "ignored", out var created);
        var replay = store.GetByIdempotencyKey("install")!;
        Assert.False(created);
        var size = current.CalculateSize();
        work.State = OperationState.Running;
        work.Phase = "Executing";
        work.ProgressPercent = 20;
        Assert.Equal("Queued", store.Get(work.OperationId)!.Phase);
        store.Save(work);
        foreach (var reply in new[] { current, duplicate, replay })
        {
            var buffer = new byte[size];
            reply.WriteTo(buffer);
            Assert.Equal("Queued", OperationHandle.Parser.ParseFrom(buffer).Phase);
        }
        store.Get(work.OperationId)!.Phase = "client edit";
        store.GetByIdempotencyKey("install")!.State = OperationState.Failed;
        Assert.Equal(work, store.Get(work.OperationId));
        Assert.Equal(work, store.GetOrCreate("install", "ignored", out _));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void CancellationCannotReplaceACompletedResult(bool accepted)
    {
        var store = new OperationStore(configuration);
        var work = store.Create("Queued");
        var stale = store.Get(work.OperationId)!;
        work.State = OperationState.Succeeded;
        work.Phase = "Completed";
        work.ProgressPercent = 100;
        work.ResultJson = "{\"done\":true}";
        store.Save(work);
        var reply = store.RecordCancellation(stale.OperationId, accepted);
        Assert.Equal(work, reply);
        Assert.Equal(work, new OperationStore(configuration).Get(work.OperationId));
        Assert.Equal(OperationState.Queued, stale.State);
    }

    [Fact]
    public void MissingExecutorReportsInterruptionAndKeepsOldSnapshot()
    {
        var store = new OperationStore(configuration);
        var work = store.Create("Queued");
        var failed = store.RecordCancellation(work.OperationId, false);
        Assert.Equal(OperationState.Failed, failed.State);
        Assert.Equal("AGENT_OPERATION_INTERRUPTED", failed.ErrorCode);
        Assert.Equal(OperationState.Queued, work.State);
        Assert.Equal(failed, new OperationStore(configuration).Get(work.OperationId));
    }

    [Fact]
    public async Task QueuedRunningAndCancellationRepliesRemainStableUntilCompletion()
    {
        var store = new OperationStore(configuration);
        var coordinator = new OperationCoordinator(store, NullLogger<OperationCoordinator>.Instance);
        var work = store.GetOrCreate("example", "Install", out _);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var queued = coordinator.Start(work, "FAILED", _ =>
        {
            entered.SetResult();
            return release.Task;
        });
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var running = store.GetByIdempotencyKey("example")!;
        var accepted = coordinator.RequestCancellation(work.OperationId);
        var canceling = store.RecordCancellation(work.OperationId, accepted);
        release.SetResult(null);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (store.Get(work.OperationId)!.State != OperationState.Canceled)
            await Task.Delay(10, timeout.Token);
        Assert.True(accepted);
        Assert.Equal((OperationState.Queued, "Queued", 0), (queued.State, queued.Phase, (int)queued.ProgressPercent));
        Assert.Equal((OperationState.Running, "Executing"), (running.State, running.Phase));
        Assert.Equal("CancellationRequested", canceling.Phase);
        Assert.Equal(OperationState.Canceled, new OperationStore(configuration).Get(work.OperationId)!.State);
    }
}
