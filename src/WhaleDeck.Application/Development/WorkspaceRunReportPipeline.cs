using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;

namespace WhaleDeck.Application.Development;

public sealed record WorkspaceRunReportClaim(WorkspaceRunClaim Execution, string Stage, WorkspaceRunnerReceipt? Receipt);

public interface IWorkspaceRunReportWork
{
    Task<WorkspaceRunReportClaim?> ClaimReportAsync(CancellationToken token);
    Task ReleaseReportAsync(WorkspaceRunReportClaim claim, string? terminalStage, CancellationToken token);
}

public interface IWorkspaceCollectedReportStore
{
    Task<WorkspaceReportWriteState> SaveCollectedAsync(WorkspaceRunReportClaim claim, WorkspaceRunReport report, CancellationToken token);
}

public sealed class WorkspaceRunReportPipeline(IWorkspaceRunReportWork work, IWorkspaceCollectedReportStore reports,
    IWorkspaceTestArtifactGateway gateway, TimeProvider clock)
{
    public async Task TickAsync(CancellationToken token)
    {
        using var tick = CancellationTokenSource.CreateLinkedTokenSource(token);
        tick.CancelAfter(TimeSpan.FromSeconds(35));
        var claim = await work.ClaimReportAsync(tick.Token);
        if (claim is null) return;
        var execution = claim.Execution;
        try
        {
            if (claim.Stage == "Collect")
            {
                if (execution.Run.CompletedAtUtc is { } completed && completed.AddDays(Retention(execution.Command)) <= clock.GetUtcNow())
                {
                    await work.ReleaseReportAsync(claim, "Attention", tick.Token);
                    return;
                }
                var report = await BuildAsync(claim, tick.Token);
                if (await reports.SaveCollectedAsync(claim, report, tick.Token) == WorkspaceReportWriteState.Expired)
                    await work.ReleaseReportAsync(claim, "Attention", tick.Token);
                return;
            }
            if (claim.Stage != "Retire" || claim.Receipt is not { TestReport.State: "Present" } receipt)
                throw new InvalidDataException("WORKSPACE_REPORT_STAGE_INVALID");
            await gateway.RetireTestArtifactAsync(execution.Actor, execution.Workspace, execution.Command, receipt, tick.Token);
            await work.ReleaseReportAsync(claim, "Complete", tick.Token);
        }
        catch (WorkspaceRunnerException error) when (claim.Stage == "Retire" &&
            error.Failure is WorkspaceRunnerFailure.NotFound or WorkspaceRunnerFailure.Integrity)
        {
            await work.ReleaseReportAsync(claim, "Attention", token);
        }
        catch (Exception error) when (!token.IsCancellationRequested && error is WorkspaceRunnerException or OperationCanceledException)
        {
            await work.ReleaseReportAsync(claim, null, token);
        }
    }

    public static WorkspaceRunOutcome Outcome(WorkspaceRunView run) => (run.State, run.Phase) switch
    {
        ("Succeeded", "Completed") => WorkspaceRunOutcome.Succeeded,
        ("Canceled", _) => WorkspaceRunOutcome.Canceled,
        ("Failed", "TimedOut") => WorkspaceRunOutcome.TimedOut,
        ("Failed", "Interrupted") => WorkspaceRunOutcome.Interrupted,
        ("Failed", "ResultUnknown") => WorkspaceRunOutcome.Unknown,
        ("Failed", _) => WorkspaceRunOutcome.Failed,
        _ => throw new InvalidDataException("WORKSPACE_REPORT_RUN_NOT_FINAL")
    };

    private async Task<WorkspaceRunReport> BuildAsync(WorkspaceRunReportClaim claim, CancellationToken token)
    {
        var (execution, _, receipt) = claim;
        var (run, workspace, actor, _, command, dispatched) = execution;
        var outcome = Outcome(run);
        var completed = run.CompletedAtUtc ?? throw new InvalidDataException("WORKSPACE_REPORT_RUN_NOT_FINAL");
        var stepId = ScopedId(run.RunId, "step");
        var artifactId = ScopedId(run.RunId, "test");
        var format = run.Task == "test" ? run.Runtime switch
        {
            "node" or "python" => WorkspaceTestFormat.JUnit,
            "dotnet" => WorkspaceTestFormat.Trx,
            _ => throw new InvalidDataException("WORKSPACE_REPORT_FORMAT_INVALID")
        } : (WorkspaceTestFormat?)null;
        List<WorkspaceReportTestSlot> slots = [];
        Dictionary<WorkspaceRegisteredTestArtifact, ArraySegment<byte>> artifacts = [];
        string? collectionSha256 = null;
        if (format is { } testFormat)
        {
            var coverageFormat = run.Runtime == "node" ? WorkspaceTestFormat.Lcov : WorkspaceTestFormat.Cobertura;
            var state = WorkspaceArtifactCollectionState.Unavailable;
            var coverageState = state;
            var coverageCount = 0;
            if (receipt?.TestReport is { } manifest)
            {
                if (manifest.Format != testFormat || !Enum.TryParse(manifest.State, out state) || !Enum.IsDefined(state))
                    throw new InvalidDataException("WORKSPACE_REPORT_MANIFEST_INVALID");
                coverageState = state;
                if (state == WorkspaceArtifactCollectionState.Present)
                {
                    try
                    {
                        var content = await gateway.ReadTestArtifactAsync(actor, workspace, command, receipt, token);
                        if (!command.UseCoverage)
                            Register(artifactId, testFormat, new(content), manifest.Sha256);
                        else if (WorkspaceCoverageCollection.Read(content, manifest) is { } collection)
                        {
                            collectionSha256 = manifest.Sha256;
                            state = collection.TestState;
                            coverageState = collection.CoverageState;
                            if (collection.Tests.Count > 0)
                                Register(artifactId, testFormat, collection.Tests);
                            coverageCount = collection.Coverage.Length;
                            for (var index = 0; index < coverageCount; index++)
                                Register(ScopedId(run.RunId, "coverage", index), coverageFormat, collection.Coverage[index]);
                        }
                        else
                            state = coverageState = WorkspaceArtifactCollectionState.IntegrityFailure;
                    }
                    catch (WorkspaceRunnerException error) when (error.Failure is WorkspaceRunnerFailure.Integrity or WorkspaceRunnerFailure.NotFound)
                    {
                        state = coverageState = error.Failure == WorkspaceRunnerFailure.Integrity
                            ? WorkspaceArtifactCollectionState.IntegrityFailure : WorkspaceArtifactCollectionState.Missing;
                    }
                }
            }
            slots.Add(new(artifactId, testFormat, state));
            if (command.UseCoverage)
            {
                for (var index = 0; index < Math.Max(1, coverageCount); index++)
                    slots.Add(new(ScopedId(run.RunId, "coverage", index), coverageFormat, coverageState));
            }
        }
        var started = dispatched ?? run.CreatedAtUtc;
        var hasHostResult = receipt is { Status: not "DependencyFailed" };
        var step = new WorkspaceReportStepEvidence(stepId, run.Runtime + "-" + run.Task,
            hasHostResult ? outcome : WorkspaceRunOutcome.Skipped, hasHostResult ? dispatched : null,
            hasHostResult ? completed : null, receipt?.RuntimeExitCode, [.. slots]);
        var input = new WorkspaceRunReportEvidence(run.WorkspaceId, run.RunId, run.RunId, actor.TraceId, actor.Subject,
            started, completed, completed.AddDays(Retention(command)), outcome, receipt?.RuntimeExitCode,
            Source(claim), EnvironmentFromSnapshot(workspace), [step]);
        var report = await new WorkspaceRunReports(new CollectedArtifacts(artifacts)).BuildAsync(input, [.. artifacts.Keys], token);
        return report with
        {
            Diagnostics = Diagnostics(claim),
            Reproduction = Reproduction(claim),
            Steps = collectionSha256 is null ? report.Steps : [report.Steps[0] with { CollectionSha256 = collectionSha256 }]
        };

        void Register(Guid id, WorkspaceTestFormat itemFormat, ArraySegment<byte> content, string? sha256 = null)
        {
            sha256 ??= Convert.ToHexStringLower(SHA256.HashData(content.AsSpan()));
            artifacts.Add(new(run.WorkspaceId, run.RunId, stepId, id, itemFormat, sha256), content);
        }
    }

    public static WorkspaceReportDiagnostics? Diagnostics(WorkspaceRunReportClaim claim) =>
        claim.Execution.Command.CaptureDiagnostics ? new(claim.Receipt?.Diagnostics) : null;

    public static WorkspaceReportReproduction? Reproduction(WorkspaceRunReportClaim claim) =>
        claim.Execution.Workspace.Environment.Services is null
            ? WorkspaceRuns.Reproduction(claim.Execution.Run, claim.Execution.Command)
            : null;

    public static WorkspaceReportEnvironment EnvironmentFromSnapshot(WorkspaceDefinition workspace) =>
        new(workspace.EnvironmentSha256, workspace.Version,
            [.. workspace.Environment.Runtimes.Select(runtime => ReportTool(runtime.Key, runtime)),
                .. (workspace.Environment.Services ?? []).Select(service => ReportTool("service-" + service.Key, service))]);

    private static WorkspaceReportTool ReportTool(string name, WorkspaceRuntimeSpec runtime) =>
        new(name, runtime.Version, runtime.Image[(runtime.Image.IndexOf('@', StringComparison.Ordinal) + 1)..]);

    public static WorkspaceReportSource Source(WorkspaceRunReportClaim claim)
    {
        if (claim.Execution.Command.CaptureSource && claim.Receipt?.Source is { } observed)
        {
            var baseline = claim.Execution.Command.SourceBaseline;
            var dirty = baseline is null ? (bool?)null : baseline.Fingerprint != observed.Fingerprint;
            return new(observed.Fingerprint, dirty == false ? baseline?.GitCommit : null, dirty,
                observed.ChangedDuringRun, claim.Execution.Command.CaptureDependencyLocks ? observed.DependencyLocks : null);
        }
        return new(null, null, null, null);
    }

    private static Guid ScopedId(Guid run, string slot, int? ordinal = null) =>
        new(SHA256.HashData(Encoding.UTF8.GetBytes(FormattableString.Invariant($"workspace-report:{run:N}:{slot}{ordinal}"))).AsSpan(0, 16));

    private static int Retention(WorkspaceRunCommand command) => command.ReportRetentionDays
        ?? throw new InvalidDataException("WORKSPACE_REPORT_RETENTION_MISSING");

    private sealed class CollectedArtifacts(IReadOnlyDictionary<WorkspaceRegisteredTestArtifact, ArraySegment<byte>> artifacts) : IWorkspaceReportArtifactReader
    {
        public ValueTask<Stream?> OpenAsync(WorkspaceRegisteredTestArtifact artifact, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult<Stream?>(artifacts.TryGetValue(artifact, out var content)
                ? new MemoryStream(content.Array!, content.Offset, content.Count, writable: false) : null);
        }
    }
}
