using System.Text.Json.Serialization;
using WhaleDeck.Application.Models;

namespace WhaleDeck.Application.Development;

public sealed record WorkspaceRunCommand(Guid RunId, string Runtime, string[] Arguments, int CpuMillis, int MemoryMiB, int DeadlineSeconds,
    bool RequireControl = false, int? ReportRetentionDays = null, bool UseSharedBudget = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool UseCoverage = false);
public sealed record WorkspaceRunnerArtifact(WorkspaceTestFormat Format, string State, int Size, string Sha256);
public sealed record WorkspaceRunnerReceipt(Guid RunId, string RequestSha256, string Status, int? RuntimeExitCode,
    WorkspaceRunnerArtifact? TestReport = null);
public enum WorkspaceRunnerFailure { Retryable, NotFound, Interrupted, Unsupported, Integrity, RestoreRequired, SharedBudgetRequired }
public sealed class WorkspaceRunnerException(WorkspaceRunnerFailure failure) : Exception("WORKSPACE_RUN_HOST_UNAVAILABLE")
{
    public WorkspaceRunnerFailure Failure { get; } = failure;
}

public interface IWorkspaceRunnerGateway
{
    Task<bool> SupportsSharedBudgetAsync(CancellationToken token) => Task.FromResult(false);
    Task<bool> SupportsCoverageAsync(CancellationToken token) => Task.FromResult(false);
    Task<bool> SupportsTrxBundleAsync(CancellationToken token) => Task.FromResult(false);
    Task<WorkspaceRunnerReceipt> StartAsync(TerminalActor actor, WorkspaceDefinition workspace, WorkspaceRunCommand command,
        CancellationToken token);
    Task<WorkspaceRunnerReceipt> ObserveAsync(TerminalActor actor, WorkspaceDefinition workspace, WorkspaceRunCommand command,
        CancellationToken token);
    Task<WorkspaceRunnerReceipt> CancelAsync(TerminalActor actor, WorkspaceDefinition workspace, WorkspaceRunCommand command,
        CancellationToken token);
    Task<WorkspaceRunnerReceipt> ReclaimAsync(TerminalActor actor, WorkspaceDefinition workspace, WorkspaceRunCommand command,
        CancellationToken token);
}

public interface IWorkspaceTestArtifactGateway
{
    Task<byte[]> ReadTestArtifactAsync(TerminalActor actor, WorkspaceDefinition workspace, WorkspaceRunCommand command,
        WorkspaceRunnerReceipt receipt, CancellationToken token);
    Task RetireTestArtifactAsync(TerminalActor actor, WorkspaceDefinition workspace, WorkspaceRunCommand command,
        WorkspaceRunnerReceipt receipt, CancellationToken token);
}
