using System.Text.Json.Serialization;
using WhaleDeck.Application.Models;

namespace WhaleDeck.Application.Development;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WorkspacePipelineInput(WorkspacePipelineStepInput[] Steps, bool IsolatedParallel = false);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WorkspacePipelineStepInput(string Key, string Runtime, string Task, string[] DependsOn);

public sealed record WorkspacePipelineStepView(string Key, string Runtime, string Task, string[] DependsOn,
    string State, string? SkipReason, Guid? RunId, DateTimeOffset? StartedAtUtc, DateTimeOffset? CompletedAtUtc, int? ExitCode);

public sealed record WorkspacePipelineView(Guid PipelineId, Guid WorkspaceId, string State, bool CancellationRequested,
    DateTimeOffset CreatedAtUtc, DateTimeOffset? CompletedAtUtc, WorkspacePipelineStepView[] Steps, bool IsolatedParallel = false);

public sealed record WorkspacePipelineStepPlan(WorkspacePipelineStepInput Input, WorkspaceRunnerFeatures Features);
public sealed record WorkspacePipelineCandidate(Guid PipelineId, WorkspaceDefinition Workspace, TerminalActor Actor);

public interface IWorkspacePipelineStore
{
    Task<WorkspacePipelineView?> ReplayAsync(Guid workspaceId, string owner, Guid idempotency, WorkspacePipelineStepInput[] steps, bool isolatedParallel,
        CancellationToken token);
    Task<WorkspacePipelineView> EnqueueAsync(WorkspaceDefinition workspace, TerminalActor actor, Guid idempotency,
        WorkspacePipelineStepPlan[] plans, bool isolatedParallel, CancellationToken token);
    Task<WorkspacePipelineView?> GetAsync(Guid workspaceId, Guid pipelineId, string owner, CancellationToken token);
    Task<WorkspacePipelineView[]> ListAsync(Guid workspaceId, string owner, CancellationToken token);
    Task<WorkspacePipelineView> CancelAsync(Guid workspaceId, Guid pipelineId, TerminalActor actor, CancellationToken token);
    Task<WorkspacePipelineCandidate?> ClaimAsync(CancellationToken token);
    Task AdvanceAsync(WorkspacePipelineCandidate candidate, bool authorized, CancellationToken token);
}

public sealed class WorkspacePipelines(WorkspaceRuns runs, IWorkspacePipelineStore store)
{
    public const string JobType = "development.workspace.pipeline";
    public const int MaximumSteps = 16;

    public async Task<WorkspacePipelineView> EnqueueAsync(TerminalActor actor, Guid workspaceId, Guid idempotency,
        WorkspacePipelineInput input, CancellationToken token)
    {
        if (idempotency == Guid.Empty) throw new ArgumentException("WORKSPACE_PIPELINE_KEY_INVALID");
        var steps = Order(input);
        var workspace = await runs.RequireAsync(actor, workspaceId, token);
        var replay = await store.ReplayAsync(workspaceId, actor.Subject, idempotency, steps, input.IsolatedParallel, token);
        if (replay is not null) return replay;

        var plans = new List<WorkspacePipelineStepPlan>(steps.Length);
        var features = new Dictionary<WorkspaceRunInput, WorkspaceRunnerFeatures>();
        foreach (var step in steps)
        {
            var task = new WorkspaceRunInput(step.Runtime, step.Task);
            if (!features.TryGetValue(task, out var supported))
            {
                supported = await runs.PrepareAsync(workspace, task, token);
                features.Add(task, supported);
            }
            if (input.IsolatedParallel && !(supported.SharedBudget && supported.IsolatedParallel))
                throw new InvalidOperationException("WORKSPACE_PIPELINE_PARALLEL_UNAVAILABLE");
            plans.Add(new(step, supported));
        }

        return await store.EnqueueAsync(workspace, actor, idempotency, plans.ToArray(), input.IsolatedParallel, token);
    }

    public async Task<WorkspacePipelineView> GetAsync(TerminalActor actor, Guid workspaceId, Guid pipelineId, CancellationToken token)
    {
        _ = await runs.RequireAsync(actor, workspaceId, token);
        return await store.GetAsync(workspaceId, pipelineId, actor.Subject, token)
            ?? throw new KeyNotFoundException("WORKSPACE_PIPELINE_NOT_FOUND");
    }

    public async Task<WorkspacePipelineView[]> ListAsync(TerminalActor actor, Guid workspaceId, CancellationToken token)
    {
        _ = await runs.RequireAsync(actor, workspaceId, token);
        return await store.ListAsync(workspaceId, actor.Subject, token);
    }

    public async Task<WorkspacePipelineView> CancelAsync(TerminalActor actor, Guid workspaceId, Guid pipelineId, CancellationToken token)
    {
        _ = await runs.RequireAsync(actor, workspaceId, token);
        return await store.CancelAsync(workspaceId, pipelineId, actor, token);
    }

    public async Task TickAsync(CancellationToken token)
    {
        var candidate = await store.ClaimAsync(token);
        if (candidate is null) return;
        bool authorized;
        try
        {
            var current = await runs.RequireAsync(candidate.Actor, candidate.Workspace.Id, token);
            authorized = WorkspaceRuns.SameActiveEnvironment(current, candidate.Workspace);
        }
        catch (Exception error) when (error is UnauthorizedAccessException or KeyNotFoundException)
        {
            authorized = false;
        }
        await store.AdvanceAsync(candidate, authorized, token);
    }

    private static WorkspacePipelineStepInput[] Order(WorkspacePipelineInput input)
    {
        if (input.Steps is not { Length: >= 1 and <= MaximumSteps }) throw InvalidGraph();
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var step in input.Steps)
        {
            if (step is null || !ValidKey(step.Key) || !keys.Add(step.Key) || step.DependsOn is null ||
                step.DependsOn.Length >= MaximumSteps || step.DependsOn.Any(dependency => !ValidKey(dependency)) ||
                step.DependsOn.Distinct(StringComparer.Ordinal).Count() != step.DependsOn.Length ||
                (step.Runtime, step.Task) is not (("dotnet", "build" or "test") or ("node" or "python", "test")))
                throw InvalidGraph();
        }

        var ordered = new List<WorkspacePipelineStepInput>(input.Steps.Length);
        var orderedKeys = new HashSet<string>(StringComparer.Ordinal);
        while (ordered.Count < input.Steps.Length)
        {
            var step = input.Steps.FirstOrDefault(item => !orderedKeys.Contains(item.Key) && item.DependsOn.All(orderedKeys.Contains));
            if (step is null) throw InvalidGraph();
            orderedKeys.Add(step.Key);
            ordered.Add(step with { DependsOn = step.DependsOn.Order(StringComparer.Ordinal).ToArray() });
        }
        return ordered.ToArray();
    }

    private static bool ValidKey(string? value) =>
        value is { Length: >= 1 and <= 32 } && char.IsAsciiLetterLower(value[0]) &&
        value.All(ch => char.IsAsciiLetterLower(ch) || char.IsAsciiDigit(ch) || ch == '-');

    private static ArgumentException InvalidGraph() => new("WORKSPACE_PIPELINE_GRAPH_INVALID");
}
