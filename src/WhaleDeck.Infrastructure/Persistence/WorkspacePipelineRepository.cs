using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using WhaleDeck.Application.Development;
using WhaleDeck.Application.Models;
using WhaleDeck.Domain.Entities;

namespace WhaleDeck.Infrastructure.Persistence;

public sealed class WorkspacePipelineRepository(PlatformDbContext db, TimeProvider clock, WorkspaceRegistrationPolicy policy)
    : IWorkspacePipelineStore
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private sealed record Pipeline(WorkspacePipelineIntent Intent, OperationJob Job);
    private sealed record StepRun(OperationJob Job, int? ExitCode);
    private sealed record StepRequest(Guid WorkspaceId, Guid PipelineId, string StepKey, string Runtime, string Task);

    public async Task<WorkspacePipelineView?> ReplayAsync(Guid workspaceId, string owner, Guid idempotency,
        WorkspacePipelineStepInput[] steps, bool isolatedParallel, CancellationToken token)
    {
        var key = idempotency.ToString("D");
        var job = await db.OperationJobs.AsNoTracking().SingleOrDefaultAsync(row =>
            row.ActorSubject == owner && row.IdempotencyKey == key, token);
        if (job is null) return null;
        if (job.JobType != WorkspacePipelines.JobType || job.ResourceId != workspaceId ||
            !JobRepository.JsonRequestsEqual(job.RequestJson, Request(workspaceId, steps, isolatedParallel)))
            throw new InvalidOperationException("WORKSPACE_PIPELINE_KEY_CONFLICT");
        return await GetAsync(workspaceId, job.Id, owner, token) ?? throw NotFound();
    }

    public Task<WorkspacePipelineView> EnqueueAsync(WorkspaceDefinition workspace, TerminalActor actor, Guid idempotency,
        WorkspacePipelineStepPlan[] plans, bool isolatedParallel, CancellationToken token) => db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
    {
        db.ChangeTracker.Clear();
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        await db.Database.ExecuteSqlRawAsync("SET LOCAL lock_timeout='3s'", token);
        var steps = plans.Select(plan => plan.Input).ToArray();
        if (await ReplayAsync(workspace.Id, actor.Subject, idempotency, steps, isolatedParallel, token) is { } replay) return replay;
        await WorkspaceMutationFence.RequireActiveAsync(db, workspace.Id, actor.Subject, token, workspace);
        if (await db.WorkspacePipelineIntents.AnyAsync(row => row.WorkspaceId == workspace.Id && row.FinishedAtUtc == null, token))
        {
            if (await ReplayAsync(workspace.Id, actor.Subject, idempotency, steps, isolatedParallel, token) is { } winner) return winner;
            throw new InvalidOperationException("WORKSPACE_PIPELINE_ALREADY_PENDING");
        }

        var now = clock.GetUtcNow();
        var job = new OperationJob
        {
            ActorSubject = actor.Subject, JobType = WorkspacePipelines.JobType, ResourceId = workspace.Id,
            IdempotencyKey = idempotency.ToString("D"), RequestJson = Request(workspace.Id, steps, isolatedParallel), CreatedAtUtc = now
        };
        var intent = new WorkspacePipelineIntent
        {
            Id = job.Id, WorkspaceId = workspace.Id, WorkspaceJson = JsonSerializer.Serialize(workspace, Json),
            LoginBinding = actor.LoginBinding, AvailableAtUtc = now, IsolatedParallel = isolatedParallel
        };
        var rows = plans.Select((plan, position) => new WorkspacePipelineStep
        {
            PipelineId = job.Id, Key = plan.Input.Key, Position = position, Runtime = plan.Input.Runtime,
            Task = plan.Input.Task, DependsOn = plan.Input.DependsOn, FeaturesJson = JsonSerializer.Serialize(plan.Features, Json)
        }).ToArray();
        var pipeline = new Pipeline(intent, job);
        db.OperationJobs.Add(job);
        db.WorkspacePipelineIntents.Add(intent);
        db.WorkspacePipelineSteps.AddRange(rows);
        Event(pipeline, actor, "queued", now);
        try
        {
            await db.SaveChangesAsync(token);
            await transaction.CommitAsync(token);
        }
        catch (DbUpdateException error) when (error.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation } postgres)
        {
            await transaction.RollbackAsync(token);
            db.ChangeTracker.Clear();
            if (await ReplayAsync(workspace.Id, actor.Subject, idempotency, steps, isolatedParallel, token) is { } winner) return winner;
            if (postgres.ConstraintName == "uq_workspace_pipeline_pending")
                throw new InvalidOperationException("WORKSPACE_PIPELINE_ALREADY_PENDING");
            throw;
        }
        return View(pipeline, rows, []);
    });

    public async Task<WorkspacePipelineView?> GetAsync(Guid workspaceId, Guid pipelineId, string owner, CancellationToken token)
    {
        var pipeline = (await ReadOwnedAsync(workspaceId, owner, pipelineId, 1, token)).SingleOrDefault();
        return pipeline is null ? null : await ReadViewAsync(pipeline, token);
    }

    public async Task<WorkspacePipelineView[]> ListAsync(Guid workspaceId, string owner, CancellationToken token)
    {
        var items = await ReadOwnedAsync(workspaceId, owner, null, 16, token);
        var ids = items.Select(item => item.Intent.Id).ToArray();
        var steps = await db.WorkspacePipelineSteps.AsNoTracking()
            .Where(row => ids.Contains(row.PipelineId))
            .OrderBy(row => row.Position).ToArrayAsync(token);
        var runs = await StepRunsAsync(workspaceId, owner, steps, token);
        var byPipeline = steps.ToLookup(row => row.PipelineId);
        return items.Select(item => View(item, byPipeline[item.Intent.Id], runs)).ToArray();
    }

    public Task<WorkspacePipelineView> CancelAsync(Guid workspaceId, Guid pipelineId, TerminalActor actor, CancellationToken token) =>
        MutateAsync(async () =>
        {
            var pipeline = await LockAsync(workspaceId, pipelineId, actor.Subject, token) ?? throw NotFound();
            if (pipeline.Intent.FinishedAtUtc is null)
            {
                var steps = await StepsAsync(pipelineId, token);
                var now = clock.GetUtcNow();
                await CancelCoreAsync(pipeline, actor, steps, "Canceled", now, token);
                await db.SaveChangesAsync(token);
            }
            return await ReadViewAsync(pipeline, token);
        }, token);

    public Task<WorkspacePipelineCandidate?> ClaimAsync(CancellationToken token) => MutateAsync<WorkspacePipelineCandidate?>(async () =>
    {
        var now = clock.GetUtcNow();
        var available = (await db.WorkspacePipelineIntents.FromSqlInterpolated($"""
            SELECT * FROM development_workspace_pipelines
            WHERE finished_at_utc IS NULL AND available_at_utc <= {now}
            ORDER BY available_at_utc, id
            LIMIT 1 FOR UPDATE SKIP LOCKED
            """).ToArrayAsync(token)).SingleOrDefault();
        if (available is null) return null;
        var job = await db.OperationJobs.AsNoTracking().SingleAsync(item => item.Id == available.Id &&
            item.JobType == WorkspacePipelines.JobType && item.ResourceId == available.WorkspaceId, token);
        var workspace = JsonSerializer.Deserialize<WorkspaceDefinition>(available.WorkspaceJson, Json)
            ?? throw new InvalidDataException("WORKSPACE_PIPELINE_SNAPSHOT_INVALID");
        if (workspace.Id != available.WorkspaceId || workspace.OwnerSubject != job.ActorSubject)
            throw new InvalidDataException("WORKSPACE_PIPELINE_SNAPSHOT_INVALID");

        available.AvailableAtUtc = now.AddSeconds(4);
        await db.SaveChangesAsync(token);
        return new(available.Id, workspace, new(job.ActorSubject, null, [], available.LoginBinding, available.Id.ToString("N"), null));
    }, token);

    public async Task AdvanceAsync(WorkspacePipelineCandidate candidate, bool authorized, CancellationToken token)
    {
        try
        {
            await MutateAsync(async () =>
            {
                var pipeline = await LockAsync(candidate.Workspace.Id, candidate.PipelineId, candidate.Actor.Subject, token);
                if (pipeline is null || pipeline.Intent.FinishedAtUtc is not null) return false;
                var now = clock.GetUtcNow();
                var steps = await StepsAsync(pipeline.Intent.Id, token);
                if (steps.Length == 0) throw new InvalidDataException("WORKSPACE_PIPELINE_STEPS_INVALID");
                if (pipeline.Job.CancelRequestedAtUtc is not null || !authorized)
                {
                    await CancelCoreAsync(pipeline, candidate.Actor, steps, authorized ? "Canceled" : "WorkspaceUnavailable", now, token);
                    await db.SaveChangesAsync(token);
                    return true;
                }

                var runs = await StepRunsAsync(pipeline.Intent.WorkspaceId, pipeline.Job.ActorSubject, steps, token);
                var active = runs.Values.Any(run => run.Job.CompletedAtUtc is null);
                if (active && !pipeline.Intent.IsolatedParallel) return false;

                // Topological positions let a skipped predecessor propagate in this transaction.
                var byKey = steps.ToDictionary(row => row.Key, StringComparer.Ordinal);
                var ready = new List<WorkspacePipelineStep>();
                foreach (var step in steps)
                {
                    if (step.RunId is not null || step.SkipReason is not null) continue;
                    if (step.DependsOn.Any(key => byKey[key].SkipReason is not null ||
                        (byKey[key].RunId is { } id && runs[id].Job is { CompletedAtUtc: not null, State: not "Succeeded" })))
                    {
                        step.SkipReason = "DependencyFailed";
                        step.SkippedAtUtc = now;
                    }
                    else if (step.DependsOn.All(key => byKey[key].RunId is { } id &&
                        runs[id].Job is { CompletedAtUtc: not null, State: "Succeeded" }))
                    {
                        ready.Add(step);
                    }
                }

                if (ready.Count > 0)
                {
                    // Each child uses the ordinary admission fence and the pipeline's original storage epoch.
                    try { await WorkspaceMutationFence.RequireActiveAsync(db, candidate.Workspace.Id, candidate.Actor.Subject, token, candidate.Workspace); }
                    catch (Exception error) when (error is InvalidOperationException or KeyNotFoundException)
                    {
                        await CancelCoreAsync(pipeline, candidate.Actor, steps, "WorkspaceUnavailable", now, token);
                        await db.SaveChangesAsync(token);
                        return true;
                    }

                    var features = JsonSerializer.Deserialize<WorkspaceRunnerFeatures>(ready[0].FeaturesJson, Json);
                    var slots = await AvailableSlotsAsync(pipeline.Intent.WorkspaceId, pipeline.Intent.IsolatedParallel,
                        features.SharedBudget, token);
                    foreach (var (step, slot) in ready.Zip(slots))
                    {
                        var stepFeatures = JsonSerializer.Deserialize<WorkspaceRunnerFeatures>(step.FeaturesJson, Json);
                        if (slot != 0 && !(stepFeatures.SharedBudget && stepFeatures.IsolatedParallel))
                            throw new InvalidDataException("WORKSPACE_PIPELINE_SNAPSHOT_INVALID");
                        var input = new WorkspaceRunInput(step.Runtime, step.Task);
                        var request = JsonSerializer.Serialize(DescribeStep(pipeline.Intent.WorkspaceId, step), Json);
                        var staged = await WorkspaceRunRepository.StageRunAsync(db, policy, candidate.Workspace, candidate.Actor,
                            input, stepFeatures, Guid.NewGuid().ToString("D"), request, now, token, slot);
                        step.RunId = staged.Job.Id;
                        pipeline.Job.StartedAtUtc ??= now;
                        pipeline.Job.State = "Running";
                        pipeline.Job.Phase = "StepQueued";
                        Event(pipeline, candidate.Actor, "step-queued", now);
                    }
                }
                else if (!active)
                {
                    if (steps.Any(step => step.RunId is null && step.SkipReason is null))
                        throw new InvalidDataException("WORKSPACE_PIPELINE_STEPS_INVALID");
                    var success = steps.All(step => step.SkipReason is null) &&
                        runs.Values.All(run => run.Job.State == "Succeeded");
                    Finish(pipeline, candidate.Actor, success ? "Succeeded" : "Failed", now);
                }
                await db.SaveChangesAsync(token);
                return true;
            }, token);
        }
        catch (DbUpdateException error) when (error.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation } postgres &&
            WorkspaceRunRepository.IsPendingSlotIndex(postgres.ConstraintName))
        {
            // A normal task took the slot after the probe. The step remains
            // waiting because its run and link were in the same transaction.
        }
    }

    private Task<Pipeline[]> ReadOwnedAsync(Guid workspaceId, string owner, Guid? pipelineId, int take, CancellationToken token) =>
        (from intent in db.WorkspacePipelineIntents.AsNoTracking()
         join job in db.OperationJobs.AsNoTracking() on intent.Id equals job.Id
         where intent.WorkspaceId == workspaceId && job.ResourceId == workspaceId &&
             job.ActorSubject == owner && job.JobType == WorkspacePipelines.JobType &&
             (pipelineId == null || intent.Id == pipelineId)
         orderby job.CreatedAtUtc descending, intent.Id descending
         select new Pipeline(intent, job)).Take(take).ToArrayAsync(token);

    private async Task<Pipeline?> LockAsync(Guid workspaceId, Guid pipelineId, string owner, CancellationToken token)
    {
        var intent = (await db.WorkspacePipelineIntents.FromSqlInterpolated($"""
            SELECT * FROM development_workspace_pipelines WHERE id = {pipelineId} AND workspace_id = {workspaceId} FOR UPDATE
            """).ToArrayAsync(token)).SingleOrDefault();
        if (intent is null) return null;
        var job = await db.OperationJobs.SingleOrDefaultAsync(row => row.Id == pipelineId && row.ResourceId == workspaceId &&
            row.ActorSubject == owner && row.JobType == WorkspacePipelines.JobType, token);
        return job is null ? null : new(intent, job);
    }

    private Task<WorkspacePipelineStep[]> StepsAsync(Guid pipelineId, CancellationToken token) => db.WorkspacePipelineSteps
        .Where(row => row.PipelineId == pipelineId).OrderBy(row => row.Position).ToArrayAsync(token);

    private async Task<int[]> AvailableSlotsAsync(Guid workspaceId, bool isolatedParallel, bool shared, CancellationToken token)
    {
        var occupied = await db.WorkspaceRunIntents.Where(row => row.WorkspaceId == workspaceId && row.FinishedAtUtc == null &&
            (!shared || !row.UseSharedBudget || row.Runtime != "code-server" || row.Task != "ide"))
            .Select(row => row.ParallelSlot).ToArrayAsync(token);
        if (!isolatedParallel) return occupied.Length == 0 ? [0] : [];
        if (occupied.Contains(0)) return [];
        return Enumerable.Range(1, 2).Except(occupied).ToArray();
    }

    private async Task CancelCoreAsync(Pipeline pipeline, TerminalActor actor, WorkspacePipelineStep[] steps, string reason,
        DateTimeOffset now, CancellationToken token)
    {
        if (pipeline.Job.CancelRequestedAtUtc is null)
        {
            pipeline.Job.CancelRequestedAtUtc = now;
            pipeline.Job.Phase = reason;
            Event(pipeline, actor, "cancel-requested", now);
        }
        foreach (var step in steps.Where(row => row.RunId is null && row.SkipReason is null))
        {
            step.SkipReason = reason;
            step.SkippedAtUtc = now;
        }

        var active = false;
        foreach (var step in steps.Where(row => row.RunId is not null))
        {
            var run = (await db.WorkspaceRunIntents.FromSqlInterpolated($"""
                SELECT * FROM development_workspace_runs
                WHERE id = {step.RunId} AND workspace_id = {pipeline.Intent.WorkspaceId} AND finished_at_utc IS NULL FOR UPDATE
                """).ToArrayAsync(token)).SingleOrDefault();
            if (run is null) continue;
            var job = await db.OperationJobs.SingleAsync(row => row.Id == run.Id && row.ResourceId == pipeline.Intent.WorkspaceId &&
                row.ActorSubject == pipeline.Job.ActorSubject && row.JobType == WorkspaceRuns.JobType, token);
            RequireStepBinding(pipeline.Intent.WorkspaceId, step, run.Runtime, run.Task, job);
            WorkspaceRunRepository.RequestCancellation(db, run, job, actor, now);
            active |= run.FinishedAtUtc is null;
        }

        if (!active) Finish(pipeline, actor, "Canceled", now);
    }

    private async Task<WorkspacePipelineView> ReadViewAsync(Pipeline pipeline, CancellationToken token)
    {
        var steps = await db.WorkspacePipelineSteps.AsNoTracking().Where(row => row.PipelineId == pipeline.Intent.Id)
            .OrderBy(row => row.Position).ToArrayAsync(token);
        return View(pipeline, steps, await StepRunsAsync(pipeline.Intent.WorkspaceId, pipeline.Job.ActorSubject, steps, token));
    }

    private async Task<Dictionary<Guid, StepRun>> StepRunsAsync(Guid workspaceId, string owner, WorkspacePipelineStep[] steps,
        CancellationToken token)
    {
        var ids = steps.Where(step => step.RunId.HasValue).Select(step => step.RunId!.Value).ToArray();
        if (ids.Length == 0) return [];
        var rows = await (from run in db.WorkspaceRunIntents.AsNoTracking()
                          join job in db.OperationJobs.AsNoTracking() on run.Id equals job.Id
                          where ids.Contains(run.Id) && run.WorkspaceId == workspaceId && job.ResourceId == workspaceId &&
                                job.ActorSubject == owner && job.JobType == WorkspaceRuns.JobType
                          select new { run.Runtime, run.Task, Job = job }).ToDictionaryAsync(item => item.Job.Id, token);
        var runs = new Dictionary<Guid, StepRun>();
        foreach (var step in steps.Where(row => row.RunId.HasValue))
        {
            var id = step.RunId!.Value;
            if (!rows.TryGetValue(id, out var row))
                throw new InvalidDataException("WORKSPACE_PIPELINE_RUN_BINDING_INVALID");
            RequireStepBinding(workspaceId, step, row.Runtime, row.Task, row.Job);
            var receipt = row.Job.ResultJson is { } raw ? JsonSerializer.Deserialize<WorkspaceRunnerReceipt>(raw, Json) : null;
            runs.Add(id, new(row.Job, receipt?.RuntimeExitCode));
        }
        return runs;
    }

    private static WorkspacePipelineView View(Pipeline pipeline, IEnumerable<WorkspacePipelineStep> steps, Dictionary<Guid, StepRun> runs) =>
        new(pipeline.Intent.Id, pipeline.Intent.WorkspaceId, pipeline.Job.State, pipeline.Job.CancelRequestedAtUtc is not null,
            pipeline.Job.CreatedAtUtc, pipeline.Job.CompletedAtUtc, steps.Select(step =>
            {
                var run = step.RunId is { } id ? runs[id] : null;
                return new WorkspacePipelineStepView(step.Key, step.Runtime, step.Task, step.DependsOn,
                    run?.Job.State ?? (step.SkipReason is null ? "Waiting" : "Skipped"), step.SkipReason, step.RunId,
                    run?.Job.StartedAtUtc, run?.Job.CompletedAtUtc ?? step.SkippedAtUtc, run?.ExitCode);
            }).ToArray(), pipeline.Intent.IsolatedParallel);

    private void Finish(Pipeline pipeline, TerminalActor actor, string state, DateTimeOffset now)
    {
        pipeline.Job.State = state;
        pipeline.Job.Phase = "Completed";
        pipeline.Job.CompletedAtUtc = pipeline.Intent.FinishedAtUtc = now;
        Event(pipeline, actor, "settled", now);
    }

    private void Event(Pipeline pipeline, TerminalActor actor, string action, DateTimeOffset now)
    {
        db.OperationJobEvents.Add(new()
        {
            JobId = pipeline.Intent.Id, Sequence = ++pipeline.Job.Version, State = pipeline.Job.State, Phase = pipeline.Job.Phase,
            MessageCode = $"workspace.pipeline.{action}", OccurredAtUtc = now
        });
        db.AuditEvents.Add(new()
        {
            ActorSubject = actor.Subject, Action = $"development.workspace.pipeline.{action}", TargetType = "workspace",
            TargetId = pipeline.Intent.WorkspaceId.ToString("D"), Result = pipeline.Job.State, JobId = pipeline.Intent.Id,
            TraceId = actor.TraceId, SourceIp = actor.SourceIp, OccurredAtUtc = now
        });
    }

    private Task<T> MutateAsync<T>(Func<Task<T>> work, CancellationToken token) =>
        db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(token);
            await db.Database.ExecuteSqlRawAsync("SET LOCAL lock_timeout='3s'", token);
            var result = await work();
            await transaction.CommitAsync(token);
            return result;
        });

    private static string Request(Guid workspaceId, WorkspacePipelineStepInput[] steps, bool isolatedParallel) =>
        isolatedParallel
            ? JsonSerializer.Serialize(new { workspaceId, steps, isolatedParallel }, Json)
            : JsonSerializer.Serialize(new { workspaceId, steps }, Json);
    private static StepRequest DescribeStep(Guid workspaceId, WorkspacePipelineStep step) =>
        new(workspaceId, step.PipelineId, step.Key, step.Runtime, step.Task);

    private static void RequireStepBinding(Guid workspaceId, WorkspacePipelineStep step, string runtime, string task, OperationJob job)
    {
        if (runtime != step.Runtime || task != step.Task ||
            JsonSerializer.Deserialize<StepRequest>(job.RequestJson, Json) != DescribeStep(workspaceId, step))
            throw new InvalidDataException("WORKSPACE_PIPELINE_RUN_BINDING_INVALID");
    }

    private static KeyNotFoundException NotFound() => new("WORKSPACE_PIPELINE_NOT_FOUND");
}
