using WhaleDeck.Application.Abstractions;
using WhaleDeck.Application.Models;
using WhaleDeck.Application.Services;
using WhaleDeck.Domain.Entities;

namespace WhaleDeck.UnitTests.Application;

public sealed class OperationServiceTests
{
    private static readonly System.Text.Json.JsonSerializerOptions ResultJson = new(System.Text.Json.JsonSerializerDefaults.Web);
    [Theory]
    [InlineData("development.workspace.run", true)]
    [InlineData("development.workspace.pipeline", true)]
    [InlineData("development.workspace.archive", true)]
    [InlineData("development.workspace.lifecycle", true)]
    [InlineData("development.workspace.unknown", false)]
    [InlineData("containers.restart", false)]
    public async Task WorkspaceLinksUseOnlyTheOriginalActorsBoundResource(string jobType, bool linked)
    {
        var id = Guid.NewGuid();
        var job = new OperationJob { Id = Guid.NewGuid(), ActorSubject = "owner", IdempotencyKey = "key",
            JobType = jobType, ResourceId = id, RequestJson = """{"workspaceId":"ignored"}""" };
        var service = new OperationService(new RecordingJobRepository { Job = job });
        foreach (var viewer in new string?[] { "owner", "Owner", "", null })
        {
            Guid? expected = linked && viewer == "owner" ? id : null;
            var detail = await service.FindAsync(job.Id, viewer, default);
            var listed = Assert.Single(await service.ListAsync(10, viewer, default));
            Assert.Equal(expected, detail!.WorkspaceId);
            Assert.Equal(expected, listed.WorkspaceId);
            var json = System.Text.Json.JsonSerializer.SerializeToElement(detail, ResultJson);
            Assert.Equal(expected.HasValue, json.TryGetProperty("workspaceId", out _));
        }
        Assert.Null((await service.FindAsync(job.Id, default))!.WorkspaceId);
        Assert.Null(Assert.Single(await service.ListAsync(10, default)).WorkspaceId);
        var empty = new OperationJob { JobType = jobType, ResourceId = Guid.Empty, ActorSubject = "owner", IdempotencyKey = "empty" };
        var missing = new OperationService(new RecordingJobRepository { Job = empty });
        Assert.Null((await missing.FindAsync(empty.Id, "owner", default))!.WorkspaceId);
    }

    [Theory]
    [InlineData("backup")]
    [InlineData("verify-backup")]
    [InlineData("cleanup-backups")]
    public async Task ApplicationBackupsRequireConfirmationAndCurrentPlan(string action)
    {
        var service = new OperationService(new RecordingJobRepository());
        var command = new OperationCommand("applications", action, "application:demo", "backup-one", "{}", null, false);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.EnqueueAsync("subject", "trace", command, default));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.EnqueueAsync("subject", "trace", command with { Confirmed = true }, default));
        var result = await service.EnqueueAsync("subject", "trace", command with { Confirmed = true, PlanHash = new string('a', 64) }, default);
        Assert.Equal("applications." + action, result.JobType);
    }
    [Theory]
    [InlineData("start")]
    [InlineData("stop")]
    [InlineData("restart")]
    [InlineData("pull")]
    [InlineData("redeploy")]
    public async Task EveryComposeWriteRequiresConfirmationAndPlan(string action)
    {
        var service = new OperationService(new RecordingJobRepository());
        var command = new OperationCommand("compose-projects", action, "application:demo", "key-1", "{}", null, false);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.EnqueueAsync("subject", "trace", command, default));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.EnqueueAsync("subject", "trace", command with { Confirmed = true }, default));
        var result = await service.EnqueueAsync("subject", "trace", command with { Confirmed = true, PlanHash = new string('a', 64) }, default);
        Assert.Equal("compose-projects." + action, result.JobType);
    }

    [Fact]
    public async Task DeleteRequiresConfirmationAndPlan()
    {
        var service = new OperationService(new RecordingJobRepository());
        var withoutConfirmation = new OperationCommand("containers", "delete", "container-1", "key-1", "{}", null, false);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.EnqueueAsync("subject", "trace", withoutConfirmation, default));

        var withoutPlan = withoutConfirmation with { Confirmed = true };
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.EnqueueAsync("subject", "trace", withoutPlan, default));
    }

    [Fact]
    public async Task AcceptedOperationCreatesLinkedJobOutboxAndAudit()
    {
        var repository = new RecordingJobRepository();
        var service = new OperationService(repository);
        var command = new OperationCommand("containers", "restart", "container-1", "key-1", "{}", null, true);

        var result = await service.EnqueueAsync("subject", "trace", command, default);

        Assert.Equal("containers.restart", result.JobType);
        Assert.NotNull(repository.Job);
        Assert.Equal(repository.Job!.Id, repository.Audit!.JobId);
        Assert.Contains(repository.Job.Id.ToString("D"), repository.Outbox!.PayloadJson, StringComparison.Ordinal);
        Assert.Equal("trace", repository.Audit.TraceId);
    }

    [Theory]
    [InlineData("STOP")]
    [InlineData("Restart")]
    [InlineData("DELETE")]
    public async Task ActionCasingCannotBypassConfirmation(string action)
    {
        var service = new OperationService(new RecordingJobRepository());
        var command = new OperationCommand("CONTAINERS", action, "container-1", "key-1", "{}", null, false);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.EnqueueAsync("subject", "trace", command, default));
    }

    [Fact]
    public async Task ContainerCreateRequiresPlan()
    {
        var service = new OperationService(new RecordingJobRepository());
        var command = new OperationCommand("containers", "create", "new", "key-1",
            "{\"parameters\":{\"image\":\"alpine:3.22\"}}", null, false);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.EnqueueAsync("subject", "trace", command, default));
    }

    [Fact]
    public async Task ContainerUpdateRequiresConfirmationAndPlan()
    {
        var service = new OperationService(new RecordingJobRepository());
        var command = new OperationCommand("containers", "update", "container-1", "key-1",
            "{\"parameters\":{}}", null, false);

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.EnqueueAsync("subject", "trace", command, default));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.EnqueueAsync("subject", "trace", command with { Confirmed = true }, default));
    }

    [Fact]
    public async Task ContainerRebuildRequiresConfirmationAndPlan()
    {
        var service = new OperationService(new RecordingJobRepository());
        var command = new OperationCommand("containers", "rebuild", "container-1", "key-1",
            "{\"parameters\":{}}", null, false);

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.EnqueueAsync("subject", "trace", command, default));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.EnqueueAsync("subject", "trace", command with { Confirmed = true }, default));
    }

    [Theory]
    [InlineData("batch-start")]
    [InlineData("batch-stop")]
    [InlineData("batch-restart")]
    [InlineData("batch-delete")]
    public async Task ContainerBatchActionsRequireConfirmationAndPlan(string action)
    {
        var service = new OperationService(new RecordingJobRepository());
        var command = new OperationCommand("containers", action, "batch", "key-1",
            "{\"parameters\":{\"containerIds\":\"[\\\"container-1\\\"]\"}}", null, false);

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.EnqueueAsync("subject", "trace", command, default));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.EnqueueAsync("subject", "trace", command with { Confirmed = true }, default));
    }

    [Theory]
    [InlineData("network-delete")]
    [InlineData("volume-delete")]
    public async Task DockerResourceDeletionRequiresConfirmationAndPlan(string action)
    {
        var service = new OperationService(new RecordingJobRepository());
        var command = new OperationCommand("docker", action, "resource-1", "key-1", "{\"parameters\":{}}", null, false);

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.EnqueueAsync("subject", "trace", command, default));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.EnqueueAsync("subject", "trace", command with { Confirmed = true }, default));
    }

    [Fact]
    public async Task DatabasePrincipalDeletionRequiresConfirmationAndPlan()
    {
        var service = new OperationService(new RecordingJobRepository());
        var command = new OperationCommand("databases", "delete-principal", "database-platform.postgres", "key-1",
            "{\"parameters\":{\"principal\":\"temporary_user\"}}", null, false);

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.EnqueueAsync("subject", "trace", command, default));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.EnqueueAsync("subject", "trace", command with { Confirmed = true }, default));
    }

    [Fact]
    public async Task BackupCancellationTargetsTheExistingJobEndpoint()
    {
        var service = new OperationService(new RecordingJobRepository());
        var command = new OperationCommand("backups", "cancel", "database-platform.postgres", "key-1",
            "{\"parameters\":{}}", null, false);

        await Assert.ThrowsAsync<ArgumentException>(() => service.EnqueueAsync("subject", "trace", command, default));
    }

    [Theory]
    [InlineData("password")]
    [InlineData("apiToken")]
    [InlineData("clientSecret")]
    [InlineData("credentialFile")]
    [InlineData("environment")]
    [InlineData("ENVIRONMENT")]
    public async Task JobParametersRejectSensitiveValues(string key)
    {
        var service = new OperationService(new RecordingJobRepository());
        var request = $"{{\"parameters\":{{\"{key}\":\"must-not-persist\"}}}}";
        var command = new OperationCommand("containers", "start", "container-1", "key-1", request, null, false);
        await Assert.ThrowsAsync<ArgumentException>(() => service.EnqueueAsync("subject", "trace", command, default));
    }

    [Theory]
    [InlineData("containers.files.acl", "Succeeded", "Succeeded", "execution")]
    [InlineData("containers.files.acl", "Failed", "Acknowledged", "execution")]
    [InlineData("containers.files.acl", "Failed", "Superseded", "execution")]
    [InlineData("containers.files.acl", "Canceled", "Canceled", "execution")]
    [InlineData("containers.files.acl", "Running", "Unknown", "execution")]
    [InlineData("containers.files.acl-plan", "Succeeded", "Ready", "planning")]
    [InlineData("containers.files.acl-plan", "Failed", "Expired", "planning")]
    public async Task AclSafeFactsAreReturnedForExactTaskStateInDetailAndList(string type, string state, string outcome, string stage)
    {
        var facts = new ContainerAclJobResults.Summary(1, Guid.NewGuid(), stage, outcome, "CONTAINER_ACL_COMPLETED",
            "access", "File", 416, false, outcome == "Unknown" ? null : true, "Completed", true, true, true, true);
        var json = System.Text.Json.JsonSerializer.Serialize(facts, ResultJson);
        var job = new OperationJob { Id = stage == "execution" ? ContainerAclWorkflowValidation.ExecutionId(facts.IntentId) : facts.IntentId, ActorSubject = "subject", IdempotencyKey = "key", JobType = type, State = state, ResultJson = json };
        var service = new OperationService(new RecordingJobRepository { Job = job });
        Assert.Equal(json, (await service.FindAsync(job.Id, default))!.ResultJson);
        Assert.Equal(json, Assert.Single(await service.ListAsync(100, default)).ResultJson);
        job.State = "Queued";
        Assert.Null((await service.FindAsync(job.Id, default))!.ResultJson);
        var ordinary = new OperationJob { ActorSubject = "subject", IdempotencyKey = "key", JobType = "containers.stop", State = state, ResultJson = json };
        var other = new OperationService(new RecordingJobRepository { Job = ordinary });
        Assert.Equal(state == "Succeeded" ? json : null, (await other.FindAsync(ordinary.Id, default))!.ResultJson);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("{}")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{broken")]
    public async Task OldOrInvalidAclResultsAreNotReturnedAsRawJson(string? result)
    {
        var job = new OperationJob { ActorSubject = "subject", IdempotencyKey = "key", JobType = "containers.files.acl", State = "Succeeded", ResultJson = result };
        var service = new OperationService(new RecordingJobRepository { Job = job });
        Assert.Null((await service.FindAsync(job.Id, default))!.ResultJson);
    }

    [Fact]
    public void AclResultRejectsUnknownMissingDuplicateAndUnsafeFields()
    {
        var facts = new ContainerAclJobResults.Summary(1, Guid.NewGuid(), "execution", "Succeeded", "CONTAINER_ACL_COMPLETED",
            "access", "File", 0, true, true, "Completed", true, true, true, true);
        var json = System.Text.Json.JsonSerializer.Serialize(facts, ResultJson);
        var job = new OperationJob { Id = ContainerAclWorkflowValidation.ExecutionId(facts.IntentId), ActorSubject = "subject", IdempotencyKey = "key", JobType = "containers.files.acl", State = "Succeeded", ResultJson = json };
        Assert.NotNull(ContainerAclJobResults.ForJob(job));
        var wrongJob = new OperationJob { ActorSubject = "subject", IdempotencyKey = "other", JobType = job.JobType, State = job.State, ResultJson = json };
        Assert.Null(ContainerAclJobResults.ForJob(wrongJob));
        foreach (var bad in new[] {
            json[..^1] + ",\"path\":\"/private\"}", json.Replace("\"schemaVersion\":1,", ""),
            json.Replace("\"schemaVersion\":1", "\"schemaVersion\":1,\"schemaVersion\":1"),
            json.Replace("\"schemaVersion\":1", "\"schemaVersion\":2"), json.Replace("\"targetMode\":0", "\"targetMode\":4095"),
            json.Replace("CONTAINER_ACL_COMPLETED", "<script>unsafe</script>"), new string('x',4097) })
        { job.ResultJson = bad; Assert.Null(ContainerAclJobResults.ForJob(job)); }
    }

    [Theory]
    [InlineData("Succeeded")]
    [InlineData("Failed")]
    public async Task CleanupOnlyExposesConfirmedIds(string state)
    {
        var id = "sha256:" + new string('a', 64);
        var json = System.Text.Json.JsonSerializer.Serialize(new { removed = new[] { id } });
        var job = new OperationJob { Id = Guid.NewGuid(), ActorSubject = "subject", IdempotencyKey = "key",
            JobType = "containers.prune", State = state, ResultJson = json };
        var service = new OperationService(new RecordingJobRepository { Job = job });
        Assert.Equal(json, (await service.FindAsync(job.Id, default))!.ResultJson);
        Assert.Equal(json, Assert.Single(await service.ListAsync(100, default)).ResultJson);
        foreach (var invalid in new[] { "null", "{", """{"removed":["other"]}""",
            """{"removed":[],"extra":"private"}""", """{"removed":[],"removed":[]}""",
            System.Text.Json.JsonSerializer.Serialize(new { removed = new[] { id, id } }) })
        {
            job.ResultJson = invalid;
            Assert.Null((await service.FindAsync(job.Id, default))!.ResultJson);
        }
        job.State = "Running";
        job.ResultJson = json;
        Assert.Null((await service.FindAsync(job.Id, default))!.ResultJson);
    }

    [Fact]
    public async Task AddingAnImageTagRequiresConfirmationAndPlan()
    {
        var service = new OperationService(new RecordingJobRepository());
        var command = new OperationCommand("containers", "image-tag", "image:sha256:" + new string('a', 64), "key", "{}", null, false);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.EnqueueAsync("subject", "trace", command, default));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.EnqueueAsync("subject", "trace", command with { Confirmed = true }, default));
        await Assert.ThrowsAsync<ArgumentException>(() => service.EnqueueAsync("subject", "trace",
            command with { Confirmed = true, PlanHash = new string('b', 64) }, default));
    }

    [Theory]
    [InlineData("postgres")]
    [InlineData("docker.io/library/postgres:17")]
    [InlineData("team_a/name__test--1:Release_2")]
    [InlineData("ghcr.io/team/app@sha256:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
    public async Task ValidPullCanBeQueuedWithoutAPlan(string image)
    {
        var repository = new RecordingJobRepository();
        var request = System.Text.Json.JsonSerializer.Serialize(new { resourceId = (string?)null, parameters = new { image }, planHash = (string?)null });
        var job = await new OperationService(repository).EnqueueAsync("owner", "trace",
            new OperationCommand("containers", "pull", null, "key", request, null, false), default);
        Assert.Equal("containers.pull", job.JobType);
        Assert.Equal("new", repository.Audit!.TargetId);
    }

    [Theory]
    [InlineData("postgres:17", "container", false)]
    [InlineData("postgres:17", null, true)]
    [InlineData(" postgres:17", null, false)]
    [InlineData("team//app:v1", null, false)]
    [InlineData("team/app:", null, false)]
    [InlineData("unknown.example/app:1", null, false)]
    [InlineData("localhost:5000/library/a", null, false)]
    [InlineData("localhost/app", null, false)]
    [InlineData("ghcr.io/app@sha256:bad", null, false)]
    [InlineData("user:secret@ghcr.io/app", null, false)]
    public async Task InvalidPullDoesNotQueueOrAudit(string image, string? resourceId, bool extra)
    {
        var repository = new RecordingJobRepository();
        var parameters = new Dictionary<string, string> { ["image"] = image };
        if (extra) parameters.Add("target", "unexpected");
        var request = System.Text.Json.JsonSerializer.Serialize(new { resourceId, parameters });
        var command = new OperationCommand("containers", "pull", resourceId, "key", request, null, false);
        await Assert.ThrowsAsync<ArgumentException>(() =>
            new OperationService(repository).EnqueueAsync("owner", "trace", command, default));
        Assert.Null(repository.Job);
        Assert.Null(repository.Outbox);
        Assert.Null(repository.Audit);
    }

    [Theory]
    [InlineData("postgres")]
    [InlineData("postgres:17")]
    [InlineData("ghcr.io/team/app:V1")]
    [InlineData("docker.io/library/postgres@sha256:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
    public void PullReceiptMatchesRequestedReferenceAndLocalId(string target)
    {
        var imageId = "sha256:" + new string('b', 64);
        string Json(object value) => System.Text.Json.JsonSerializer.Serialize(value);
        string? Read(string image, string result, string? resourceId = null) =>
            OperationService.ImageWriteResult("containers.pull", "Succeeded",
                Json(new { resourceId, parameters = new { image } }), result);
        var receipt = Json(new { imageId, target });
        Assert.Equal(receipt, Read(target, receipt));
        Assert.Null(Read(target, receipt, "image:" + imageId));
        Assert.Null(Read(target + "2", receipt));
        Assert.Null(Read(target, Json(new { imageId, target, extra = "private" })));
        Assert.Null(Read("user:secret@example.org/app", Json(new { imageId, target = "user:secret@example.org/app" })));
    }

    [Fact]
    public void LocalTagReceiptMustMatchBothFieldsWithoutRegistryDigest()
    {
        var imageId = "sha256:" + new string('a', 64);
        const string target = "sample:v2";
        var request = System.Text.Json.JsonSerializer.Serialize(new { resourceId = "image:" + imageId, parameters = new { target } });
        var receipt = System.Text.Json.JsonSerializer.Serialize(new { imageId, target });
        string? Read(string? result) => OperationService.ImageWriteResult("containers.image-tag", "Succeeded", request, result);
        Assert.Equal(receipt, Read(receipt));
        Assert.Null(Read(null));
        Assert.Null(Read("{}"));
        Assert.Null(Read(receipt.Replace("sample:v2", "sample:v1")));
        Assert.Null(Read(receipt.Replace(imageId, "sha256:" + new string('b', 64))));
        Assert.Null(Read(receipt.Replace("{", "{\"target\":\"sample:v1\",")));
        Assert.Null(OperationService.ImageWriteResult("containers.image-push", "Succeeded", request, receipt));
    }

    [Theory]
    [InlineData("image-tag", "image:sha256:")]
    [InlineData("image-push", "image:sha256:")]
    [InlineData("image-build", "build:demo:")]
    public async Task ImageWriteRequiresConfirmationAndOnlyQueuesOneTarget(string action, string prefix)
    {
        var service = new OperationService(new RecordingJobRepository());
        var resourceId = prefix + new string('a', 64);
        var planHash = new string('b', 64);
        const string target = "ghcr.io/team/sample:v2";
        OperationCommand Command(object parameters) => new("containers", action, resourceId, "key",
            System.Text.Json.JsonSerializer.Serialize(new { resourceId, parameters, planHash }), planHash, true);
        var command = Command(new { target });
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.EnqueueAsync("subject", "trace", command with { Confirmed = false }, default));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.EnqueueAsync("subject", "trace", command with { PlanHash = null }, default));
        await Assert.ThrowsAsync<ArgumentException>(() => service.EnqueueAsync("subject", "trace", Command(new { target, extra = "x" }), default));
        await Assert.ThrowsAsync<ArgumentException>(() => service.EnqueueAsync("subject", "trace", Command(new { target = "https://invalid" }), default));
        await Assert.ThrowsAsync<ArgumentException>(() => service.EnqueueAsync("system:task", "trace", command, default));
        var job = await service.EnqueueAsync("subject", "trace", command, default);
        Assert.Equal("containers." + action, job.JobType);
    }

    private sealed class RecordingJobRepository : IJobRepository
    {
        public OperationJob? Job { get; set; }
        public OutboxMessage? Outbox { get; private set; }
        public AuditEvent? Audit { get; private set; }

        public Task<OperationJob> EnqueueAsync(OperationJob job, OutboxMessage outbox, AuditEvent audit, CancellationToken cancellationToken)
        {
            Job = job;
            Outbox = outbox;
            Audit = audit;
            return Task.FromResult(job);
        }

        public Task<OperationJob?> FindAsync(Guid id, CancellationToken cancellationToken) => Task.FromResult(Job?.Id == id ? Job : null);
        public Task<IReadOnlyCollection<OperationJob>> ListAsync(int take, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyCollection<OperationJob>>(Job is null ? [] : [Job]);
        public Task<IReadOnlyCollection<OperationJobEvent>> ListEventsAsync(Guid id, long afterSequence, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyCollection<OperationJobEvent>>([]);
        public Task RequestCancellationAsync(Guid id, string actorSubject, CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
