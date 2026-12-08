using System.Collections.Immutable;
using System.Text.Json.Serialization;
using WhaleDeck.Application.Models;

namespace WhaleDeck.Application.Development;

public sealed record WorkspaceRunCommand(Guid RunId, string Runtime, string[] Arguments, int CpuMillis, int MemoryMiB, int DeadlineSeconds,
    bool RequireControl = false, int? ReportRetentionDays = null, bool UseSharedBudget = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool UseCoverage = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool CaptureSource = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WorkspaceRunSourceBaseline? SourceBaseline = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool CaptureDiagnostics = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool CaptureDiagnosticLocations = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool CaptureStackFrames = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool CaptureDependencyLocks = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool CaptureResourceTimeline = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] int ParallelSlot = 0,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool CaptureOutput = false);
public sealed record WorkspaceRunSourceBaseline(string Fingerprint, string? GitCommit);
public sealed record WorkspaceRunnerSourceSnapshot(string Fingerprint, bool? ChangedDuringRun,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WorkspaceDependencyLocks? DependencyLocks = null);
public sealed record WorkspaceDependencyLocks(ImmutableArray<WorkspaceDependencyLock> Files, bool Limited);
public sealed record WorkspaceDependencyLock(string File, string Sha256);
public sealed record WorkspaceRunnerDiagnostics(long OutputBytes, int ScannedBytes, int ScanLimitBytes,
    bool ScanLimited, ImmutableArray<string> UntrustedErrorCodes, bool ErrorCodesLimited,
    ImmutableArray<string> UntrustedCategories, int ResourceSamples, ImmutableSortedDictionary<string, long> ResourceMaxima,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WorkspaceRunnerDiagnosticLocations? Locations = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WorkspaceRunnerStackFrames? StackFrames = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WorkspaceResourceTimeline? ResourceTimeline = null);
public sealed record WorkspaceResourceTimeline(ImmutableArray<WorkspaceResourcePoint> Points, bool Limited);
public sealed record WorkspaceResourcePoint(int ElapsedMs, long CpuUsageUsec, long MemoryCurrentBytes);
public sealed record WorkspaceOutputEvent(int Sequence, int ElapsedMs, string Stream, string Kind, string? Code, int? Count);
public sealed record WorkspaceOutputLog(ImmutableArray<WorkspaceOutputEvent> Items, bool Limited);
public sealed record WorkspaceRunnerTelemetry(WorkspaceResourceTimeline? Timeline, WorkspaceOutputLog? Output);
public sealed record WorkspaceRunnerDiagnosticLocations(ImmutableArray<WorkspaceRunnerDiagnosticLocation> Items, bool Limited);
public sealed record WorkspaceRunnerDiagnosticLocation(string File, int Line, int Column, string Code);
public sealed record WorkspaceRunnerStackFrames(ImmutableArray<WorkspaceRunnerStackFrame> Items, bool Limited);
public sealed record WorkspaceRunnerStackFrame(string File, int Line,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Column = null);
public sealed record WorkspaceRunnerArtifact(WorkspaceTestFormat Format, string State, int Size, string Sha256);
public sealed record WorkspaceRunnerReceipt(Guid RunId, string RequestSha256, string Status, int? RuntimeExitCode,
    WorkspaceRunnerArtifact? TestReport = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WorkspaceRunnerSourceSnapshot? Source = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WorkspaceRunnerDiagnostics? Diagnostics = null);
public enum WorkspaceRunnerFailure { Retryable, NotFound, Interrupted, Unsupported, Integrity, RestoreRequired, SharedBudgetRequired }
public sealed class WorkspaceRunnerException(WorkspaceRunnerFailure failure) : Exception("WORKSPACE_RUN_HOST_UNAVAILABLE")
{
    public WorkspaceRunnerFailure Failure { get; } = failure;
}

public readonly record struct WorkspaceRunnerFeatures(bool SharedBudget, bool TrxBundle, bool Coverage, bool Source,
    bool Diagnostics, bool DiagnosticLocations, bool StackFrames = false, bool DependencyLocks = false, bool PythonTests = false,
    bool ResourceTimeline = false, bool IsolatedParallel = false, bool LiveOutput = false, bool PostgresService = false);

public interface IWorkspaceRunnerGateway
{
    async Task<WorkspaceRunnerFeatures> GetFeaturesAsync(WorkspaceRunInput input, CancellationToken token)
    {
        var shared = await SupportsSharedBudgetAsync(token);
        var coverage = input.Task == "test" && await SupportsCoverageAsync(token);
        var trx = !coverage && input is { Runtime: "dotnet", Task: "test" } && await SupportsTrxBundleAsync(token);
        var source = input.Task != "ide" && await SupportsSourceAsync(token);
        var diagnostics = input.Task != "ide" && await SupportsDiagnosticsAsync(token);
        var diagnosticLocations = diagnostics && input.Runtime == "dotnet" && await SupportsDiagnosticLocationsAsync(token);
        var stackFrames = input switch
        {
            { Runtime: "dotnet" } when diagnosticLocations => await SupportsStackFramesAsync(token),
            { Runtime: "node", Task: "test" } when diagnostics => await SupportsNodeStackFramesAsync(token),
            { Runtime: "python", Task: "test" } when diagnostics => await SupportsPythonStackFramesAsync(token),
            _ => false
        };
        var dependencyLocks = source && await SupportsDependencyLocksAsync(token);
        var pythonTests = input is { Runtime: "python", Task: "test" } && await SupportsPythonTestsAsync(token);
        var resourceTimeline = diagnostics && await SupportsResourceTimelineAsync(token);
        return new(shared, trx, coverage, source, diagnostics, diagnosticLocations, stackFrames, dependencyLocks, pythonTests, resourceTimeline,
            LiveOutput: shared && resourceTimeline && await SupportsLiveOutputAsync(token));
    }


    Task<bool> SupportsSharedBudgetAsync(CancellationToken token) => Task.FromResult(false);
    Task<bool> SupportsStackFramesAsync(CancellationToken token) => Task.FromResult(false);
    Task<bool> SupportsNodeStackFramesAsync(CancellationToken token) => Task.FromResult(false);
    Task<bool> SupportsPythonStackFramesAsync(CancellationToken token) => Task.FromResult(false);
    Task<bool> SupportsDiagnosticLocationsAsync(CancellationToken token) => Task.FromResult(false);
    Task<bool> SupportsDiagnosticsAsync(CancellationToken token) => Task.FromResult(false);
    Task<bool> SupportsLiveOutputAsync(CancellationToken token) => Task.FromResult(false);
    Task<bool> SupportsResourceTimelineAsync(CancellationToken token) => Task.FromResult(false);
    Task<bool> SupportsSourceAsync(CancellationToken token) => Task.FromResult(false);
    Task<bool> SupportsDependencyLocksAsync(CancellationToken token) => Task.FromResult(false);
    Task<bool> SupportsPythonTestsAsync(CancellationToken token) => Task.FromResult(false);
    Task<bool> SupportsCoverageAsync(CancellationToken token) => Task.FromResult(false);
    Task<bool> SupportsTrxBundleAsync(CancellationToken token) => Task.FromResult(false);
    Task<WorkspaceResourceTimeline?> ReadLiveResourcesAsync(TerminalActor actor, WorkspaceDefinition workspace,
        WorkspaceRunCommand command, CancellationToken token) =>
        Task.FromException<WorkspaceResourceTimeline?>(new WorkspaceRunnerException(WorkspaceRunnerFailure.Unsupported));
    async Task<WorkspaceRunnerTelemetry> ReadLiveTelemetryAsync(TerminalActor actor, WorkspaceDefinition workspace,
        WorkspaceRunCommand command, CancellationToken token) =>
        new(await ReadLiveResourcesAsync(actor, workspace, command, token), null);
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
