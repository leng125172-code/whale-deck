using System.Text.Json;
using Microsoft.Extensions.Configuration;
using WhaleDeck.Application.Development;
using WhaleDeck.Application.Models;
using WhaleDeck.Infrastructure.Agent;

// Only the isolated no-NIC guest creates this socket and fixture.
const string home = "/run/wd-restore-rpc";
if (args.Length != 1 || !OperatingSystem.IsLinux() ||
    !Guid.TryParseExact(File.ReadAllText("/probe/run-id").Trim(), "D", out var run) ||
    run != Guid.Parse(File.ReadAllText("/sys/class/dmi/id/product_uuid").Trim()) ||
    Directory.GetDirectories("/sys/class/net").Any(path => Path.GetFileName(path) != "lo")) return 2;
try
{
    var line = Console.ReadLine();
    if (line is not { Length: > 0 and <= 4096 }) return 2;
    using var doc = JsonDocument.Parse(line);
    var envelope = doc.RootElement;
    var submission = envelope.GetProperty("submission");
    var verify = submission.GetProperty("verification");
    var storage = verify.GetProperty("storage");
    var epoch = verify.GetProperty("expectedEpoch").GetInt64();
    var task = new WorkspaceArchiveTask(verify.GetProperty("taskId").GetGuid(), verify.GetProperty("archiveId").GetGuid(),
        verify.GetProperty("phase").GetString()!, epoch, verify.GetProperty("planSha256").GetString()!,
        verify.GetProperty("receiptSha256").GetString()!);
    var reference = new WorkspaceRestoreReference(submission.GetProperty("taskId").GetGuid(), task,
        envelope.TryGetProperty("requestSha256", out var digest) ? digest.GetString()! : "");
    var actor = new TerminalActor("restore-qa", null, [], new string('a', 64), "restore-rpc-qa", null);
    var workspace = new WorkspaceDefinition(storage.GetProperty("workspaceId").GetGuid(), "qa", actor.Subject,
        storage.GetProperty("rootId").GetString()!, WorkspaceStorageAllocation.Allocated, 3,
        new(100, 128, storage.GetProperty("diskMiB").GetInt32()), new(1, []),
        storage.GetProperty("environmentSha256").GetString()!, DateTimeOffset.UtcNow)
        { LifecycleState = WorkspaceLifecycle.Stopped, LifecycleVersion = epoch };
    using var gateway = new AgentGateway(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
    {
        ["Agent:SocketPath"] = home + "/state/agent.sock",
        ["Agent:CapabilityKeyFile"] = home + "/key"
    }).Build());
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
    if (args[0] == "observe")
    {
        var state = await gateway.ObserveRestoreAsync(actor, workspace, reference, timeout.Token);
        Console.WriteLine(JsonSerializer.Serialize(new { taskId = reference.TaskId, status = state.Status,
            requestSha256 = state.RequestSha256, submissionSha256 = state.SubmissionSha256 }));
        return 0;
    }
    var action = args[0] switch
    {
        "submit" => WorkspaceRestoreAction.Submit,
        "run" => WorkspaceRestoreAction.Run,
        "recover" => WorkspaceRestoreAction.Recover,
        "cancel" => WorkspaceRestoreAction.Cancel,
        "cleanup" => WorkspaceRestoreAction.Cleanup,
        "release" => WorkspaceRestoreAction.Release,
        _ => throw new InvalidDataException("Unsupported restore action")
    };
    var reply = await gateway.ExecuteRestoreAsync(actor, workspace, reference, action, timeout.Token);
    Console.WriteLine(JsonSerializer.Serialize(new { taskId = reply.Reference.TaskId, action = args[0],
        requestSha256 = reply.Reference.RequestSha256, submissionSha256 = reply.SubmissionSha256 }));
    return 0;
}
catch (WorkspaceArchiveException error)
{
    Console.Error.WriteLine("WD_RPC " + error.Failure);
    return 3;
}
catch (Exception error)
{
    Console.Error.WriteLine("WD_RPC " + error.GetType().Name);
    return 4;
}
