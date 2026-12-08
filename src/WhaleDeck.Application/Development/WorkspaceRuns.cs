using System.Text.Json.Serialization;
using WhaleDeck.Application.Models;

namespace WhaleDeck.Application.Development;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WorkspaceRunInput(string Runtime, string Task);
public sealed record WorkspaceRunView(Guid RunId, Guid WorkspaceId, string Runtime, string Task, string State, string Phase,
    DateTimeOffset CreatedAtUtc, DateTimeOffset? CompletedAtUtc, bool CancellationRequested, string? ErrorCode, string? HostStatus,
    string? ReportStatus = null, int? ExitCode = null, WorkspaceRunActivity? Activity = null);
public sealed record WorkspaceRunPage(WorkspaceRunView[] Items, Guid? NextAfter);
public sealed record WorkspaceRunMilestone(long Sequence, string Kind, DateTimeOffset OccurredAtUtc);
public sealed record WorkspaceRunActivity(WorkspaceRunMilestone[] Items, long? NextAfter, bool IsSettled);
public sealed record WorkspaceRunResources(string State, WorkspaceResourceTimeline? Timeline = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WorkspaceOutputLog? Output = null);
public sealed record WorkspaceRunResourceTarget(WorkspaceRunView Run, WorkspaceDefinition Workspace, WorkspaceRunCommand Command);
public sealed record WorkspaceDesktopTestSession(WorkspaceSessionTarget Target, Guid SessionId, DateTimeOffset AccessExpiresAtUtc);
public sealed record WorkspaceRunClaim(WorkspaceRunView Run, WorkspaceDefinition Workspace, TerminalActor Actor, Guid Lease,
    WorkspaceRunCommand Command, DateTimeOffset? DispatchedAtUtc);

public interface IWorkspaceRunStore
{
    Task<WorkspaceRunView?> ReplayAsync(WorkspaceDefinition workspace, TerminalActor actor, Guid key, WorkspaceRunInput input,
        CancellationToken token);
    Task<WorkspaceRunView> EnqueueAsync(WorkspaceDefinition workspace, TerminalActor actor, Guid key, WorkspaceRunInput input,
        CancellationToken token, bool useSharedBudget = false, WorkspaceDesktopTestSession? desktop = null,
        bool useTrxBundle = false, bool useCoverage = false, bool captureSource = false, bool captureDiagnostics = false,
        bool captureDiagnosticLocations = false, bool captureStackFrames = false, bool captureDependencyLocks = false,
        bool captureResourceTimeline = false, bool captureOutput = false);
    Task<WorkspaceRunView?> GetAsync(Guid workspaceId, Guid runId, string owner, CancellationToken token, long? afterEvent = null);
    Task<WorkspaceRunResourceTarget?> GetResourceTargetAsync(Guid workspaceId, Guid runId, string owner, CancellationToken token);
    Task<WorkspaceRunPage> ListAsync(Guid workspaceId, string owner, Guid? after, int take, CancellationToken token,
        bool testsOnly = false, bool activeOnly = false);
    Task<WorkspaceRunView> CancelAsync(Guid workspaceId, Guid runId, TerminalActor actor, CancellationToken token);
    Task<WorkspaceRunView> CancelDesktopTestAsync(WorkspaceDefinition workspace, Guid runId, TerminalActor actor,
        WorkspaceDesktopTestSession desktop, CancellationToken token);
    Task<WorkspaceRunClaim?> ClaimAsync(CancellationToken token);
    Task<bool> EnterDispatchAsync(WorkspaceRunClaim claim, CancellationToken token);
    Task DeferAsync(WorkspaceRunClaim claim, CancellationToken token);
    Task FinishAsync(WorkspaceRunClaim claim, string state, string phase, string? errorCode, WorkspaceRunnerReceipt? receipt,
        CancellationToken token);
}

public sealed class WorkspaceRuns(DevelopmentWorkspaces access, IDevelopmentWorkspaceRegistry registry,
    WorkspaceRegistrationPolicy policy, IWorkspaceRunStore queue, IWorkspaceRunnerGateway? runner = null)
{
    public const string JobType = "development.workspace.run";
    public const int DeadlineSeconds = 180;
    private static readonly string[] DotnetBundleArguments =
        ["/usr/share/dotnet/dotnet", "test", "--results-directory", "/tmp/whaledeck-results",
            "--logger", "trx;LogFilePrefix=tests", "-maxcpucount:1", "-p:TestTfmsInParallel=false", "--disable-build-servers"];
    private static readonly string[] DotnetTestArguments =
        ["/usr/share/dotnet/dotnet", "test", "--results-directory", "/tmp/whaledeck-results", "--logger", "trx;LogFileName=tests.trx"];
    private static readonly string[] LegacyDotnetTestArguments =
        [.. DotnetTestArguments[..2], "--no-restore", .. DotnetTestArguments[2..]];
    private static readonly string[] PythonTestArguments =
        ["/usr/local/bin/python3", "-I", "-B", "-m", "pytest", "-p", "no:cacheprovider", "-o", "pythonpath=.",
            "--junitxml=/tmp/whaledeck-results/tests.xml"];
    private static readonly string[] PythonCoverageArguments =
        [.. PythonTestArguments, "--cov=.", "--cov-branch", "--cov-config=/dev/null",
            "--cov-report=xml:/tmp/whaledeck-results/coverage.cobertura.xml"];

    public Task<WorkspaceRunView> EnqueueAsync(TerminalActor actor, Guid id, Guid key, WorkspaceRunInput input, CancellationToken token) =>
        EnqueueCoreAsync(actor, id, key, input, token);

    public Task<WorkspaceRunView> EnqueueDesktopTestAsync(TerminalActor actor, WorkspaceDesktopTestSession desktop,
        Guid key, string runtime, CancellationToken token) =>
        EnqueueCoreAsync(actor, desktop.Target.WorkspaceId, key, new(runtime, "test"), token, desktop);

    private async Task<WorkspaceRunView> EnqueueCoreAsync(TerminalActor actor, Guid id, Guid key, WorkspaceRunInput input,
        CancellationToken token, WorkspaceDesktopTestSession? desktop = null)
    {
        if (key == Guid.Empty) throw new ArgumentException("WORKSPACE_RUN_KEY_INVALID");
        _ = Arguments(input);
        var workspace = await RequireAsync(actor, id, token);
        if (desktop is null)
        {
            var replay = await queue.ReplayAsync(workspace, actor, key, input, token);
            if (replay is not null) return replay;
        }
        var features = await PrepareAsync(workspace, input, token);
        var coverage = input.Task == "test" && features.Coverage;
        var bundle = !coverage && input is { Runtime: "dotnet", Task: "test" } && features.TrxBundle;
        return await queue.EnqueueAsync(workspace, actor, key, input, token, features.SharedBudget, desktop, bundle, coverage,
            input.Task != "ide" && features.Source, input.Task != "ide" && features.Diagnostics,
            input.Runtime == "dotnet" && features.Diagnostics && features.DiagnosticLocations, features.StackFrames,
            features.DependencyLocks, features.ResourceTimeline, features.LiveOutput);
    }

    internal async Task<WorkspaceRunnerFeatures> PrepareAsync(WorkspaceDefinition workspace, WorkspaceRunInput input, CancellationToken token)
    {
        if (workspace.LifecycleState != "Active") throw new InvalidOperationException("WORKSPACE_LIFECYCLE_INACTIVE");
        if (workspace.State != WorkspaceStorageAllocation.Allocated ||
            !workspace.Environment.Runtimes.Any(pin => pin.Key == input.Runtime))
            throw new InvalidOperationException("WORKSPACE_RUN_RUNTIME_UNAVAILABLE");
        var features = runner is null ? default : await runner.GetFeaturesAsync(input, token);
        if (input.Runtime == "python" && !features.PythonTests)
            throw new InvalidOperationException("WORKSPACE_RUN_RUNTIME_UNAVAILABLE");
        if (workspace.Environment.Services is not null && !(features.SharedBudget && features.PostgresService))
            throw new InvalidOperationException("WORKSPACE_RUN_AGENT_POSTGRES_REQUIRED");
        return features;
    }

    public async Task<WorkspaceRunView> GetAsync(TerminalActor actor, Guid id, Guid runId, CancellationToken token,
        bool testsOnly = false, long? afterEvent = null)
    {
        if (afterEvent is < 0 or > 9_007_199_254_740_991) throw new ArgumentException("WORKSPACE_RUN_EVENT_CURSOR_INVALID");
        _ = await RequireAsync(actor, id, token);
        var run = await queue.GetAsync(id, runId, actor.Subject, token, afterEvent);
        if (run is null || testsOnly && run.Task != "test") throw new KeyNotFoundException("WORKSPACE_RUN_NOT_FOUND");
        return run;
    }

    public async Task<WorkspaceRunPage> ListAsync(TerminalActor actor, Guid id, Guid? after, int take,
        CancellationToken token, bool testsOnly = false, bool activeOnly = false)
    {
        if (after == Guid.Empty || take is < 1 or > 100) throw new ArgumentException("WORKSPACE_RUN_PAGE_INVALID");
        _ = await RequireAsync(actor, id, token);
        return await queue.ListAsync(id, actor.Subject, after, take, token, testsOnly, activeOnly);
    }

    public async Task<WorkspaceRunResources> ReadLiveResourcesAsync(TerminalActor actor, Guid id, Guid runId, CancellationToken token)
    {
        var current = await RequireAsync(actor, id, token);
        var target = await queue.GetResourceTargetAsync(id, runId, actor.Subject, token)
            ?? throw new KeyNotFoundException("WORKSPACE_RUN_NOT_FOUND");
        if (target.Run.CompletedAtUtc is not null || target.Run.CancellationRequested || !SameActiveEnvironment(current, target.Workspace))
            return new("Ended");
        if (runner is null || !target.Command.CaptureResourceTimeline || !target.Command.UseSharedBudget)
            return new("Unavailable");
        if (target.Run.State != "Running") return new("Pending");

        WorkspaceRunnerTelemetry telemetry;
        try { telemetry = await runner.ReadLiveTelemetryAsync(actor, target.Workspace, target.Command, token); }
        catch (WorkspaceRunnerException error)
        {
            return new(error.Failure == WorkspaceRunnerFailure.NotFound ? "Pending" : "Unavailable");
        }
        var output = target.Command.CaptureOutput ? telemetry.Output : null;
        if (telemetry.Timeline is null && output is null) return new("Pending");
        var rechecked = await RequireAsync(actor, id, token);
        var latest = await queue.GetAsync(id, runId, actor.Subject, token);
        return latest is { State: "Running", CompletedAtUtc: null, CancellationRequested: false } &&
               SameActiveEnvironment(rechecked, target.Workspace)
            ? new("Live", telemetry.Timeline, output)
            : new("Ended");
    }

    internal static bool SameActiveEnvironment(WorkspaceDefinition current, WorkspaceDefinition expected) =>
        current.LifecycleState == "Active" && current.LifecycleVersion == expected.LifecycleVersion &&
        current.State == WorkspaceStorageAllocation.Allocated && current.Version == expected.Version &&
        current.StorageRootId == expected.StorageRootId && current.EnvironmentSha256 == expected.EnvironmentSha256 &&
        current.Budget == expected.Budget;

    public async Task<WorkspaceRunView> CancelAsync(TerminalActor actor, Guid id, Guid runId, CancellationToken token)
    {
        _ = await RequireAsync(actor, id, token);
        return await queue.CancelAsync(id, runId, actor, token);
    }

    public async Task<WorkspaceRunView> CancelDesktopTestAsync(TerminalActor actor, WorkspaceDesktopTestSession desktop,
        Guid runId, CancellationToken token)
    {
        if (runId == Guid.Empty) throw new ArgumentException("WORKSPACE_TEST_REQUEST_INVALID");
        var workspace = await RequireAsync(actor, desktop.Target.WorkspaceId, token);
        return await queue.CancelDesktopTestAsync(workspace, runId, actor, desktop, token);
    }

    public async Task<string[]> ListDesktopTestRuntimesAsync(TerminalActor actor, Guid id, CancellationToken token)
    {
        var workspace = await RequireAsync(actor, id, token);
        var python = workspace.Environment.Runtimes.Any(pin => pin.Key == "python") && runner is not null &&
            (await runner.GetFeaturesAsync(new("python", "test"), token)).PythonTests;
        return workspace.Environment.Runtimes.Where(pin => pin.Key is "node" or "dotnet" || python && pin.Key == "python")
            .Select(pin => pin.Key).ToArray();
    }

    internal async Task<WorkspaceDefinition> RequireAsync(TerminalActor actor, Guid id, CancellationToken token)
    {
        await access.RequireCreatorAsync(actor, token);
        var workspace = await registry.FindAsync(id, actor.Subject, token) ?? throw new KeyNotFoundException("WORKSPACE_NOT_FOUND");
        if (!policy.StorageRootIds.Contains(workspace.StorageRootId, StringComparer.Ordinal))
            throw new UnauthorizedAccessException("WORKSPACE_RUN_ROOT_REVOKED");
        return workspace;
    }

    public static WorkspaceRunCommand BindCommand(Guid runId, WorkspaceDefinition workspace, WorkspaceRunInput input, int retentionDays,
        bool useSharedBudget = false, bool useTrxBundle = false, bool useCoverage = false, bool captureSource = false,
        WorkspaceRunSourceBaseline? sourceBaseline = null, bool captureDiagnostics = false,
        bool captureDiagnosticLocations = false, bool captureStackFrames = false, bool captureDependencyLocks = false,
        bool captureResourceTimeline = false, int parallelSlot = 0, bool captureOutput = false)
    {
        var testStackFrames = input is { Runtime: "node" or "python", Task: "test" } && captureDiagnostics && captureStackFrames;
        return new(runId, input.Runtime, Arguments(input, useTrxBundle, useCoverage, testStackFrames),
            workspace.Budget.CpuMillis, workspace.Budget.MemoryMiB,
            input.Task == "ide" ? 1800 : DeadlineSeconds, RequireControl: true,
            ReportRetentionDays: input.Task == "ide" ? null : retentionDays, UseSharedBudget: useSharedBudget,
            UseCoverage: input.Task == "test" && useCoverage,
            CaptureSource: input.Task != "ide" && captureSource,
            SourceBaseline: input.Task != "ide" && captureSource ? sourceBaseline : null,
            CaptureDiagnostics: input.Task != "ide" && captureDiagnostics,
            CaptureDiagnosticLocations: input.Runtime == "dotnet" && captureDiagnostics && captureDiagnosticLocations,
            CaptureStackFrames: testStackFrames ||
                input.Runtime == "dotnet" && captureDiagnostics && captureDiagnosticLocations && captureStackFrames,
            CaptureDependencyLocks: input.Task != "ide" && captureSource && captureDependencyLocks,
            CaptureResourceTimeline: input.Task != "ide" && captureDiagnostics && captureResourceTimeline,
            ParallelSlot: parallelSlot,
            CaptureOutput: input.Task != "ide" && useSharedBudget && captureDiagnostics && captureResourceTimeline && captureOutput);
    }

    private static string[] Arguments(WorkspaceRunInput input, bool useTrxBundle = false, bool useCoverage = false,
        bool testStackFrames = false) =>
        (input.Runtime, input.Task) switch
    {
        ("python", "test") => PythonArguments(useCoverage, testStackFrames),
        ("dotnet", "test") when useCoverage => [.. DotnetBundleArguments, "--collect", "XPlat Code Coverage"],
        ("node", "test") => NodeTestArguments(useCoverage, testStackFrames),
        ("dotnet", "build") => ["/usr/share/dotnet/dotnet", "build"],
        ("dotnet", "test") when useTrxBundle => [.. DotnetBundleArguments],
        ("dotnet", "test") => [.. DotnetTestArguments],
        ("code-server", "ide") => ["/usr/bin/code-server", "--socket", "/tmp/whaledeck-ide/ide.sock",
            "--socket-mode", "0600", "--auth", "none", "--disable-telemetry", "--disable-update-check",
            "--disable-proxy", "--disable-file-downloads", "--user-data-dir", "/tmp/whaledeck-code-server/data",
            "--extensions-dir", "/tmp/whaledeck-code-server/extensions", "/work"],
        _ => throw new ArgumentException("WORKSPACE_RUN_TASK_INVALID")
    };

    private static string[] PythonArguments(bool coverage, bool stackFrames)
    {
        var arguments = coverage ? PythonCoverageArguments : PythonTestArguments;
        return stackFrames ? [.. arguments, "--tb=native"] : [.. arguments];
    }

    private static string[] NodeTestArguments(bool coverage, bool stackFrames)
    {
        var arguments = new List<string> { "/usr/local/bin/node", "--test" };
        if (coverage) arguments.Add("--experimental-test-coverage");
        arguments.AddRange(["--test-reporter=junit", "--test-reporter-destination=/tmp/whaledeck-results/tests.xml"]);
        if (coverage) arguments.AddRange(["--test-reporter=lcov", "--test-reporter-destination=/tmp/whaledeck-results/coverage.lcov"]);
        if (stackFrames) arguments.AddRange(["--test-reporter=spec", "--test-reporter-destination=stderr"]);
        return [.. arguments];
    }

    internal static WorkspaceReportReproduction? Reproduction(WorkspaceRunView run, WorkspaceRunCommand command)
    {
        if (run.RunId != command.RunId || run.Runtime != command.Runtime ||
            command.CpuMillis is < 100 or > 64000 || command.MemoryMiB is < 128 or > 1048576 ||
            command.DeadlineSeconds is < 1 or > 3600 || command.Arguments is not { Length: > 0 })
            return null;

        var input = new WorkspaceRunInput(run.Runtime, run.Task);
        var approved = input switch
        {
            { Runtime: "node" or "python", Task: "test" } => command.Arguments.SequenceEqual(
                Arguments(input, useCoverage: command.UseCoverage, testStackFrames: command.CaptureStackFrames)),
            { Runtime: "dotnet", Task: "build" } => !command.UseCoverage && command.Arguments.SequenceEqual(Arguments(input)),
            { Runtime: "dotnet", Task: "test" } when command.UseCoverage =>
                command.Arguments.SequenceEqual(Arguments(input, useCoverage: true)),
            { Runtime: "dotnet", Task: "test" } => command.Arguments.SequenceEqual(DotnetTestArguments) ||
                command.Arguments.SequenceEqual(DotnetBundleArguments) || command.Arguments.SequenceEqual(LegacyDotnetTestArguments),
            _ => false
        };
        if (!approved) return null;

        var tool = run.Runtime switch
        {
            "dotnet" => FormattableString.Invariant($"DOTNET_PROCESSOR_COUNT={(command.CpuMillis + 999) / 1000} dotnet"),
            "python" when command.UseCoverage => "COVERAGE_FILE=\"$wd_result_dir/.coverage\" python3",
            "python" => "python3",
            _ => "node"
        };
        var invocation = tool + " " + string.Join(' ', command.Arguments.Skip(1).Select(ShellArgument));
        var script = run.Task == "test"
            ? "(\n  set -e\n  wd_result_dir=\"$(mktemp -d)\"\n  printf '%s\\n' \"$wd_result_dir\"\n  " + invocation + "\n)"
            : invocation;
        return new(run.Runtime, run.Task, script, command.CpuMillis, command.MemoryMiB, command.DeadlineSeconds);

        static string ShellArgument(string argument) => argument switch
        {
            "/tmp/whaledeck-results" => "\"$wd_result_dir\"",
            "--test-reporter-destination=/tmp/whaledeck-results/tests.xml" => "--test-reporter-destination=\"$wd_result_dir/tests.xml\"",
            "--test-reporter-destination=/tmp/whaledeck-results/coverage.lcov" => "--test-reporter-destination=\"$wd_result_dir/coverage.lcov\"",
            "--junitxml=/tmp/whaledeck-results/tests.xml" => "--junitxml=\"$wd_result_dir/tests.xml\"",
            "--cov-report=xml:/tmp/whaledeck-results/coverage.cobertura.xml" => "--cov-report=xml:\"$wd_result_dir/coverage.cobertura.xml\"",
            _ when argument.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' or ':' or '=') => argument,
            _ => "'" + argument.Replace("'", "'\"'\"'", StringComparison.Ordinal) + "'"
        };
    }
}
