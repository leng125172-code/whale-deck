using System.Text.Json;
using WhaleDeck.Application.Abstractions;
using WhaleDeck.Application.Development;
using WhaleDeck.Application.Models;

namespace WhaleDeck.Application.Services;

/// <summary>Retries a terminal operation as a new, independently authorized job.</summary>
public sealed class JobRetryService(IJobRepository jobs, IAgentGateway agent, OperationService operations,
    ApplicationConfigurationService? applicationConfiguration = null)
{
    public async Task<JobRetryContextDto> GetContextAsync(Guid id, CancellationToken cancellationToken) =>
        (await ReadAsync(id, cancellationToken)).Context;

    public async Task<JobRetryPlanDto> PlanAsync(Guid id, string? inputTicket, CancellationToken cancellationToken, string? actorSubject = null)
    {
        var retry = await ReadAsync(id, cancellationToken);
        var parameters = PrepareParameters(retry.Context, retry.Parameters, inputTicket);
        if (retry.Area == "applications" && retry.Action == "configure")
        {
            if (applicationConfiguration is null || actorSubject is null || inputTicket is null || retry.Context.ResourceId is null)
                throw new InvalidOperationException("A new configuration input and current administrator are required.");
            var snapshot = await applicationConfiguration.ReadAsync(retry.Context.ResourceId, cancellationToken);
            return new JobRetryPlanDto(retry.Context, await applicationConfiguration.PlanAsync(actorSubject,
                retry.Context.ResourceId, snapshot.Fingerprint, inputTicket, cancellationToken));
        }
        var command = new OperationCommand(retry.Area, retry.Action, retry.Context.ResourceId, "preview", "{}", null, true);
        var plan = OperationService.RequiresPlan(command)
            ? await agent.PlanAsync(retry.Area, retry.Action, retry.Context.ResourceId, parameters, cancellationToken)
            : null;
        return new JobRetryPlanDto(retry.Context, plan);
    }

    public async Task<JobDto> RetryAsync(Guid id, string actorSubject, string traceId, string idempotencyKey,
        string? planHash, string? inputTicket, bool confirmed, CancellationToken cancellationToken)
    {
        if (!confirmed) throw new InvalidOperationException("Retrying an operation requires explicit confirmation.");
        var retry = await ReadAsync(id, cancellationToken);
        if (idempotencyKey == retry.OriginalKey)
            throw new ArgumentException("A retry must use a new idempotency key.");
        var parameters = PrepareParameters(retry.Context, retry.Parameters, inputTicket);
        if (retry.Area == "applications" && retry.Action == "configure")
        {
            if (applicationConfiguration is null || retry.Context.ResourceId is null) throw new InvalidOperationException("Application configuration is unavailable.");
            parameters["expectedFingerprint"] = (await applicationConfiguration.ReadAsync(retry.Context.ResourceId, cancellationToken)).Fingerprint;
        }
        // The failed task and its events stay intact. A new job/outbox/audit record
        // receives a fresh Agent operation ID and passes the ordinary safety checks.
        var request = JsonSerializer.Serialize(new { resourceId = retry.Context.ResourceId, parameters, planHash, retriedFromJobId = id });
        return await operations.EnqueueAsync(actorSubject, traceId,
            new OperationCommand(retry.Area, retry.Action, retry.Context.ResourceId, idempotencyKey, request, planHash, confirmed, id),
            cancellationToken);
    }

    private async Task<(JobRetryContextDto Context, string Area, string Action, Dictionary<string, string> Parameters, string OriginalKey)> ReadAsync(
        Guid id, CancellationToken cancellationToken)
    {
        var source = await jobs.FindAsync(id, cancellationToken) ?? throw new KeyNotFoundException("Job was not found.");
        if (WhaleDeck.Application.Sites.WebsiteJobs.UsesWebsiteWorkflow(source.JobType))
            throw new InvalidOperationException("WEBSITE_PUBLICATION_DEDICATED_PLAN_REQUIRED");
        if (source.JobType == WorkspaceRuns.JobType)
            throw new InvalidOperationException("WORKSPACE_RUN_DEDICATED_ENQUEUE_REQUIRED");
        if (source.JobType == WorkspaceLifecycle.JobType)
            throw new InvalidOperationException("WORKSPACE_LIFECYCLE_BOUND_ACTION_REQUIRED");
        if (source.JobType == WorkspacePipelines.JobType)
            throw new InvalidOperationException("WORKSPACE_PIPELINE_DEDICATED_ENQUEUE_REQUIRED");
        if (source.JobType == WorkspaceArchives.JobType)
            throw new InvalidOperationException("WORKSPACE_ARCHIVE_DEDICATED_ENQUEUE_REQUIRED");
        if (ContainerRecycleArchiveRetirementJobResults.IsRetirement(source.JobType)) throw new InvalidOperationException("Archive retirement requires a new signed plan and explicit confirmation.");
        if (source.JobType is "containers.files.recycle-purge-plan" or "containers.files.recycle-purge") throw new InvalidOperationException("Container recycle purge requires a new source-bound plan and explicit confirmation; generic retry cannot repeat deletion.");
        if (source.JobType is "containers.files.recycle-restore-plan" or "containers.files.recycle-restore") throw new InvalidOperationException("Container recycle restoration requires a new source-bound plan and explicit confirmation; generic retry cannot repeat restoration.");
        if (source.JobType is "containers.files.recycle-plan" or "containers.files.recycle") throw new InvalidOperationException("Container recycling requires a new instance/version-bound plan and explicit confirmation; generic retry cannot repeat removal.");
        if (source.JobType is "containers.files.recursive-acl-restore-plan" or "containers.files.recursive-acl-restore") throw new InvalidOperationException("Recursive ACL restoration requires a new source/tree-bound plan and explicit confirmation; generic retry cannot repeat writes.");
        if (source.JobType is "containers.files.recursive-acl-plan" or "containers.files.recursive-acl") throw new InvalidOperationException("Recursive ACL changes require a new tree/version-bound plan and explicit confirmation; generic retry cannot repeat metadata writes.");
        if (source.JobType is "containers.files.acl-plan" or "containers.files.acl") throw new InvalidOperationException("Container ACL changes require a new inode/version-bound ACL plan and explicit confirmation; generic retry cannot repeat metadata writes.");
        if (source.JobType is "containers.files.recursive-ownership-plan" or "containers.files.recursive-ownership") throw new InvalidOperationException("Recursive ownership changes require a new tree/version-bound plan and explicit confirmation; generic retry cannot repeat a partial batch.");
        if (source.JobType is "containers.files.recursive-permission-plan" or "containers.files.recursive-permission") throw new InvalidOperationException("Recursive permission changes require a new tree/version-bound plan and explicit confirmation; generic retry cannot repeat a partial batch.");
        if (source.JobType is "containers.files.ownership-plan" or "containers.files.ownership") throw new InvalidOperationException("Container ownership changes require a new inode/version-bound plan and explicit confirmation; generic retry cannot repeat chown.");
        if (source.JobType is "containers.files.permission-plan" or "containers.files.permission") throw new InvalidOperationException("Container permissions require a new inode/version-bound plan and explicit confirmation; generic retry cannot repeat chmod.");
        if (source.JobType is "containers.files.copy-plan" or "containers.files.copy") throw new InvalidOperationException("Container copies require a new instance/source-bound plan and explicit confirmation; generic retry cannot repeat copy.");
        if (source.JobType is "containers.files.move-plan" or "containers.files.move") throw new InvalidOperationException("Container moves require a new instance/source-bound plan and explicit confirmation; generic retry cannot repeat source removal.");
        if (source.JobType == "containers.files.mkdir") throw new InvalidOperationException("Container directories require a new instance/parent-bound plan; generic retry cannot repeat mkdir.");
        if (source.JobType is "files.upload" or "containers.files.upload" or "containers.files.restore") throw new InvalidOperationException("File uploads require a new version-bound plan and explicitly selected file; generic retry cannot resend bytes.");
        if (source.State is not ("Failed" or "Canceled" or "RolledBack"))
            throw new InvalidOperationException("Only failed, canceled or rolled-back jobs can be retried.");
        var kind = source.JobType.Split('.', 2);
        if (kind.Length != 2) throw new InvalidOperationException("The task has no registered operation to retry.");
        using var request = JsonDocument.Parse(source.RequestJson);
        var resourceId = request.RootElement.TryGetProperty("resourceId", out var resource) ? resource.GetString() : null;
        var parameters = request.RootElement.TryGetProperty("parameters", out var values) && values.ValueKind == JsonValueKind.Object
            ? values.EnumerateObject().ToDictionary(item => item.Name, item => item.Value.GetString() ?? string.Empty, StringComparer.Ordinal)
            : new Dictionary<string, string>();
        if (source.JobType.Equals(ApplicationRestoreTrial.JobType, StringComparison.OrdinalIgnoreCase) &&
            (source.JobType != ApplicationRestoreTrial.JobType ||
             !await operations.CanRehearseAsync(resourceId, parameters, cancellationToken)))
            throw new InvalidOperationException("RESTORE_TRIAL_SOURCE_UNAVAILABLE");
        var requiresInput = parameters.Remove("inputTicket");
        var inputKind = requiresInput ? parameters.GetValueOrDefault("inputKind", "password") : null;
        return (new JobRetryContextDto(id, source.JobType, resourceId, requiresInput, inputKind), kind[0], kind[1], parameters, source.IdempotencyKey);
    }

    private static Dictionary<string, string> PrepareParameters(JobRetryContextDto context, Dictionary<string, string> parameters,
        string? inputTicket)
    {
        if (context.RequiresInput)
        {
            if (string.IsNullOrWhiteSpace(inputTicket) || inputTicket.Length > 256)
                throw new InvalidOperationException("Restage the required input before retrying this task.");
            parameters["inputTicket"] = inputTicket;
        }
        else if (!string.IsNullOrEmpty(inputTicket))
            throw new ArgumentException("This task does not accept replacement input.");
        return parameters;
    }
}
