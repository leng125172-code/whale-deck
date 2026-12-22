using System.Text.Json;
using System.Text.RegularExpressions;
using WhaleDeck.Application.Abstractions;
using WhaleDeck.Application.Development;
using WhaleDeck.Application.Models;
using WhaleDeck.Application.Security;
using WhaleDeck.Domain.Entities;

namespace WhaleDeck.Application.Services;

public sealed class OperationService(IJobRepository jobs, IApplicationBackupExportRepository? exports = null)
{
    private static readonly Dictionary<string, HashSet<string>> AllowedActions =
        new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase)
        {
            ["containers"] = new(StringComparer.OrdinalIgnoreCase)
                { "create", "start", "stop", "restart", "delete", "pull", "image-tag", "image-push", "image-build", "prune", "update", "rebuild", "batch-start", "batch-stop", "batch-restart", "batch-delete" },
            ["docker"] = new(StringComparer.OrdinalIgnoreCase) { "validate-settings", "apply-settings", "network-create", "network-delete", "volume-delete" },
            ["databases"] = new(StringComparer.OrdinalIgnoreCase) { "create", "delete", "create-principal", "delete-principal", "disable-principal", "grant", "rotate", "terminate-connection" },
            // Active backups are canceled through the job cancellation API so
            // cancellation targets a concrete persisted Agent operation.
            ["backups"] = new(StringComparer.OrdinalIgnoreCase) { "run", "verify", "save-policy" },
            ["applications"] = new(StringComparer.OrdinalIgnoreCase) { "install", "start", "stop", "restart", "update", "reinstall", "uninstall", "configure", "backup", "verify-backup", "rehearse-restore", "cleanup-backups" },
            ["compose-projects"] = new(StringComparer.OrdinalIgnoreCase) { "start", "stop", "restart", "pull", "redeploy" },
            ["host"] = new(StringComparer.OrdinalIgnoreCase) { "update-check", "update-install", "reboot", "systemd-start", "systemd-stop", "systemd-restart" },
            ["config-repository"] = new(StringComparer.OrdinalIgnoreCase) { "snapshot", "commit-push" },
            ["platform"] = new(StringComparer.OrdinalIgnoreCase) { "diagnose", "plan-update", "apply-update", "rollback", "diagnostic-bundle" },
            ["identity"] = new(StringComparer.OrdinalIgnoreCase) { "create-user", "update-user", "disable-user", "create-sso", "update-sso" },
            [ReleaseAuditScan.Area] = new(StringComparer.OrdinalIgnoreCase) { ReleaseAuditScan.Action }
        };

    public Task<JobDto> EnqueueReleaseAuditScanAsync(string actorSubject, string traceId, string releaseSha256,
        string idempotencyKey, CancellationToken cancellationToken) =>
        EnqueueAsync(actorSubject, traceId, new OperationCommand(
            ReleaseAuditScan.Area, ReleaseAuditScan.Action, releaseSha256, idempotencyKey, "{}", null, false), cancellationToken);

    public Task<bool> CanRehearseAsync(string? resource, IReadOnlyDictionary<string, string>? parameters,
        CancellationToken token) => ApplicationRestoreTrial.AuthorizedAsync(exports, resource, parameters, token);

    public async Task<JobDto> EnqueueAsync(string actorSubject, string traceId, OperationCommand command, CancellationToken cancellationToken)
    {
        command = command with { Area = command.Area.ToLowerInvariant(), Action = command.Action.ToLowerInvariant() };
        if (!AllowedActions.TryGetValue(command.Area, out var actions) || !actions.Contains(command.Action))
        {
            throw new ArgumentException("The requested management action is not registered.");
        }
        if (RequiresConfirmation(command) && !command.Confirmed)
        {
            throw new InvalidOperationException("This action requires explicit confirmation.");
        }
        if (RequiresPlan(command) && string.IsNullOrWhiteSpace(command.PlanHash))
        {
            throw new InvalidOperationException("This action requires a current plan hash.");
        }
        if (string.IsNullOrWhiteSpace(command.IdempotencyKey) || command.IdempotencyKey.Length > 128)
        {
            throw new ArgumentException("A valid idempotency key is required.");
        }
        if (command.Area == ReleaseAuditScan.Area)
        {
            var digest = ReleaseAuditScan.RequireDigest(command.ResourceId);
            command = command with { RequestJson = JsonSerializer.Serialize(new
            {
                resourceId = digest, parameters = new Dictionary<string, string>(), planHash = (string?)null,
                retriedFromJobId = command.RetriedFromJobId
            }) };
        }
        RejectSensitiveParameters(command.RequestJson);
        if (command is { Area: "containers", Action: "pull" })
        {
            using var doc = JsonDocument.Parse(command.RequestJson);
            if (command.ResourceId is not null || command.PlanHash is not null ||
                !TryReadImagePull(doc.RootElement, out _))
                throw new ArgumentException("Specify one image from an approved registry.");
        }
        if (command.Action is "image-tag" or "image-push" or "image-build")
        {
            using var doc = JsonDocument.Parse(command.RequestJson);
            var data = doc.RootElement;
            if (actorSubject.StartsWith("system:", StringComparison.Ordinal) ||
                !data.TryGetProperty("resourceId", out var source) || source.GetString() != command.ResourceId ||
                !Regex.IsMatch(command.ResourceId ?? "", command.Action == "image-build" ? BuildResourcePattern : @"\Aimage:sha256:[a-f0-9]{64}\z") ||
                !data.TryGetProperty("planHash", out var hash) || hash.GetString() != command.PlanHash ||
                !data.TryGetProperty("parameters", out var options) || options.ValueKind != JsonValueKind.Object ||
                options.EnumerateObject().Count() != 1 || !options.TryGetProperty("target", out var target) ||
                target.ValueKind != JsonValueKind.String || target.GetString() is not { Length: > 0 and <= 255 } name ||
                !ValidImageTarget(name, command.Action == "image-push"))
                throw new ArgumentException("An explicit repository tag and a matching plan are required.");
        }
        if (command.Action == ApplicationRestoreTrial.Action)
        {
            using var doc = JsonDocument.Parse(command.RequestJson);
            var data = doc.RootElement;
            if (actorSubject.StartsWith("system:", StringComparison.Ordinal) ||
                data.GetProperty("resourceId").GetString() != command.ResourceId ||
                data.GetProperty("planHash").GetString() != command.PlanHash ||
                !await CanRehearseAsync(command.ResourceId,
                    data.GetProperty("parameters").Deserialize<Dictionary<string, string>>(), cancellationToken))
                throw new InvalidOperationException("RESTORE_TRIAL_SOURCE_UNAVAILABLE");
        }

        var job = new OperationJob
        {
            JobType = $"{command.Area}.{command.Action}",
            ActorSubject = actorSubject,
            ResourceId = Guid.TryParse(command.ResourceId, out var resourceId) ? resourceId : null,
            IdempotencyKey = command.IdempotencyKey,
            RequestJson = command.RequestJson
        };
        var outbox = new OutboxMessage { MessageType = "OperationRequested", PayloadJson = $"{{\"jobId\":\"{job.Id:D}\"}}" };
        var audit = new AuditEvent
        {
            ActorSubject = actorSubject,
            Action = job.JobType,
            TargetType = command.Area,
            TargetId = command.ResourceId ?? "new",
            Result = "Accepted",
            JobId = job.Id,
            TraceId = traceId,
            DetailJson = command.RetriedFromJobId is { } sourceJobId
                ? JsonSerializer.Serialize(new { retriedFromJobId = sourceJobId }) : "{}"
        };
        return Map(await jobs.EnqueueAsync(job, outbox, audit, cancellationToken));
    }

    public Task<JobDto?> FindAsync(Guid id, CancellationToken cancellationToken) =>
        FindAsync(id, null, cancellationToken);

    public async Task<JobDto?> FindAsync(Guid id, string? viewer, CancellationToken cancellationToken)
    {
        var job = await jobs.FindAsync(id, cancellationToken);
        return job is null ? null : MapForViewer(job, viewer);
    }

    public Task<IReadOnlyCollection<JobDto>> ListAsync(int take, CancellationToken cancellationToken) =>
        ListAsync(take, null, cancellationToken);

    public async Task<IReadOnlyCollection<JobDto>> ListAsync(int take, string? viewer, CancellationToken cancellationToken) =>
        (await jobs.ListAsync(Math.Clamp(take, 1, 200), cancellationToken)).Select(job => MapForViewer(job, viewer)).ToArray();

    private static JobDto MapForViewer(OperationJob job, string? viewer)
    {
        var result = Map(job);
        if (!string.IsNullOrWhiteSpace(viewer) && viewer == job.ActorSubject &&
            job.ResourceId is Guid workspaceId && workspaceId != Guid.Empty &&
            job.JobType is WorkspaceRuns.JobType or WorkspacePipelines.JobType or WorkspaceArchives.JobType or WorkspaceLifecycle.JobType)
            return result with { WorkspaceId = workspaceId };
        return result;
    }

    public async Task<IReadOnlyCollection<JobEventDto>> EventsAsync(Guid id, long afterSequence, CancellationToken cancellationToken) =>
        (await jobs.ListEventsAsync(id, afterSequence, cancellationToken)).Select(item => new JobEventDto(item.Sequence, item.State, item.Phase, item.ProgressPercent, item.MessageCode, item.OccurredAtUtc)).ToArray();

    public async Task<JobEventBatchDto?> EventBatchAsync(Guid id, long afterSequence, CancellationToken cancellationToken)
    {
        // Read status BEFORE events. A terminal job and its final event commit
        // atomically; querying events first can miss that commit and close early.
        // Terminal snapshots must still be drained across every bounded page.
        var job = await jobs.FindAsync(id, cancellationToken);
        if (job is null) return null;
        var terminal = job.State is "Succeeded" or "Failed" or "Canceled" or "RolledBack";
        return new(await EventsAsync(id, afterSequence, cancellationToken), terminal);
    }

    public Task CancelAsync(Guid id, string actorSubject, CancellationToken cancellationToken) =>
        jobs.RequestCancellationAsync(id, actorSubject, cancellationToken);

    private static bool RequiresConfirmation(OperationCommand command) => command.Area == "compose-projects" || command.Action is
        "backup" or "verify-backup" or "rehearse-restore" or "cleanup-backups" or "configure" or "stop" or "restart" or "delete" or "delete-principal" or "image-tag" or "image-push" or "image-build" or "prune" or "apply-settings" or "uninstall" or
        "update" or "rebuild" or "reinstall" or "reboot" or "update-install" or "commit-push" or "apply-update" or "rollback" or
        "network-delete" or "volume-delete" or
        "batch-start" or "batch-stop" or "batch-restart" or "batch-delete";

    internal static bool RequiresPlan(OperationCommand command) => command.Area == "compose-projects" || command.Action is
        "backup" or "verify-backup" or "rehearse-restore" or "cleanup-backups" or "configure" or "create" or "delete" or "delete-principal" or "image-tag" or "image-push" or "image-build" or "prune" or "apply-settings" or "install" or "update" or "rebuild" or "reinstall" or "uninstall" or
        "update-install" or "reboot" or "commit-push" or "apply-update" or "rollback" or
        "network-create" or "network-delete" or "volume-delete" or
        "batch-start" or "batch-stop" or "batch-restart" or "batch-delete";

    private static readonly System.Buffers.SearchValues<char> ImageIdHex = System.Buffers.SearchValues.Create("0123456789abcdef");

    private const string BuildResourcePattern = @"\Abuild:[a-z0-9][a-z0-9-]{0,47}:[a-f0-9]{64}\z";

    private static bool ValidImageTarget(string name, bool push) =>
        Regex.IsMatch(name, !push
            ? @"\A[a-z0-9][a-z0-9._/-]*:[A-Za-z0-9_][A-Za-z0-9_.-]{0,127}\z"
            : @"\A[a-z0-9.:-]+/[a-z0-9._/-]+:[A-Za-z0-9_][A-Za-z0-9_.-]{0,127}\z",
            RegexOptions.NonBacktracking);

    private static bool TryReadImagePull(JsonElement request, out string? image)
    {
        image = null;
        return request.ValueKind == JsonValueKind.Object &&
            request.TryGetProperty("resourceId", out var id) && id.ValueKind == JsonValueKind.Null &&
            (!request.TryGetProperty("planHash", out var plan) || plan.ValueKind == JsonValueKind.Null) &&
            request.TryGetProperty("parameters", out var options) && options.ValueKind == JsonValueKind.Object &&
            options.EnumerateObject().Count() == 1 && options.TryGetProperty("image", out var value) &&
            value.ValueKind == JsonValueKind.String && ImagePullReference.IsValid(image = value.GetString());
    }

    public static bool IsImageWrite(string jobType) =>
        jobType is "containers.pull" or "containers.image-tag" or "containers.image-push" or "containers.image-build";

    public static string? ImageWriteResult(string jobType, string state, string requestJson, string? resultJson)
    {
        if (state != "Succeeded" || resultJson is not { Length: > 0 and <= 1024 }) return null;
        try
        {
            using var request = JsonDocument.Parse(requestJson);
            using var response = JsonDocument.Parse(resultJson);
            var result = response.RootElement;
            var input = request.RootElement;
            if (result.ValueKind != JsonValueKind.Object || result.EnumerateObject().Count() != (jobType is "containers.image-tag" or "containers.pull" ? 2 : 3) ||
                result.GetProperty("imageId").GetString() is not { } id ||
                result.GetProperty("target").GetString() is not { Length: > 0 and <= 255 } target ||
                !IsDigest(id)) return null;
            if (jobType == "containers.pull")
                return TryReadImagePull(input, out var image) && image == target
                    ? JsonSerializer.Serialize(new { imageId = id, target }) : null;
            var parameters = input.GetProperty("parameters");
            if (input.GetProperty("resourceId").GetString() is not { } resource ||
                parameters.GetProperty("target").GetString() != target ||
                !ValidImageTarget(target, jobType == "containers.image-push")) return null;
            if (jobType == "containers.image-tag")
                return resource == "image:" + id ? JsonSerializer.Serialize(new { imageId = id, target }) : null;
            if (jobType == "containers.image-build")
            {
                if (!Regex.IsMatch(resource, BuildResourcePattern) ||
                    result.GetProperty("contextSha256").GetString() != resource[^64..]) return null;
                return JsonSerializer.Serialize(new { imageId = id, target, contextSha256 = resource[^64..] });
            }
            if (jobType != "containers.image-push" || resource != "image:" + id ||
                result.GetProperty("digest").GetString() is not { } digest || !IsDigest(digest)) return null;
            return JsonSerializer.Serialize(new { imageId = id, target, digest });
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or KeyNotFoundException) { return null; }

        static bool IsDigest(string value) => value.Length == 71 && value.StartsWith("sha256:", StringComparison.Ordinal) &&
            !value.AsSpan(7).ContainsAnyExcept(ImageIdHex);
    }

    public static string? ImageCleanupResult(string state, string? json)
    {
        if (state is not ("Succeeded" or "Failed") || string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || root.EnumerateObject().Count() != 1 ||
                !root.TryGetProperty("removed", out var removed) || removed.ValueKind != JsonValueKind.Array)
                return null;
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var value in removed.EnumerateArray())
            {
                if (value.ValueKind != JsonValueKind.String || value.GetString() is not { Length: 71 } id ||
                    !id.StartsWith("sha256:", StringComparison.Ordinal) ||
                    id.AsSpan(7).ContainsAnyExcept(ImageIdHex) || !ids.Add(id)) return null;
            }
            return JsonSerializer.Serialize(new { removed = ids.Order(StringComparer.Ordinal) });
        }
        catch (JsonException) { return null; }
    }

    // Cancellation is recorded separately so the Worker can keep tracking the active operation.
    internal static string VisibleState(OperationJob job) =>
        job.JobType is ApplicationRestoreTrial.JobType or "containers.image-build" && job.CancelRequestedAtUtc is not null && job.State is "Queued" or "Running" or "Waiting"
            ? "CancelRequested" : job.State;

    private static JobDto Map(OperationJob job) => new(job.Id, job.JobType, VisibleState(job), job.Phase, job.ProgressPercent, job.ErrorCode,
        job.CreatedAtUtc, job.CompletedAtUtc, IsImageWrite(job.JobType) ? ImageWriteResult(job.JobType, job.State, job.RequestJson, job.ResultJson) :
            job.JobType == "containers.prune" ? ImageCleanupResult(job.State, job.ResultJson) :
            ContainerRecycleArchiveRetirementJobResults.IsRetirement(job.JobType)
            ? ContainerRecycleArchiveRetirementJobResults.ForJob(job) : job.JobType is "containers.files.acl" or "containers.files.acl-plan"
            ? ContainerAclJobResults.ForJob(job) : job.JobType is "containers.files.recursive-acl-restore" or "containers.files.recursive-acl-restore-plan"
                ? ContainerRecursiveAclRestoreJobResults.ForJob(job) : job.JobType is "containers.files.recycle" or "containers.files.recycle-plan" ? ContainerRecycleJobResults.ForJob(job) : job.JobType is "containers.files.recycle-restore" or "containers.files.recycle-restore-plan" ? ContainerRecycleRestoreJobResults.ForJob(job) : job.JobType is "containers.files.recycle-purge" or "containers.files.recycle-purge-plan" ? ContainerRecyclePurgeJobResults.ForJob(job) : job.JobType is "containers.files.recycle-archive" or "containers.files.recycle-archive-plan" ? ContainerRecycleArchiveJobResults.ForJob(job) : job.State == "Succeeded" ? job.ResultJson : null);

    private static void RejectSensitiveParameters(string requestJson)
    {
        using var document = JsonDocument.Parse(requestJson);
        if (!document.RootElement.TryGetProperty("parameters", out var parameters) || parameters.ValueKind != JsonValueKind.Object) return;
        foreach (var property in parameters.EnumerateObject())
        {
            if (property.Name.Equals("environment", StringComparison.OrdinalIgnoreCase) ||
                property.Name.Contains("password", StringComparison.OrdinalIgnoreCase) ||
                property.Name.Contains("secret", StringComparison.OrdinalIgnoreCase) ||
                property.Name.Contains("token", StringComparison.OrdinalIgnoreCase) ||
                property.Name.Contains("credential", StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException("Sensitive values must use the one-time secret workflow and cannot be queued in job parameters.");
            }
        }
    }
}
