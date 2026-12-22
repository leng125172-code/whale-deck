using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using WhaleDeck.Application.Models;
using WhaleDeck.Application.Services;
using WhaleDeck.Domain.Entities;
using WhaleDeck.Infrastructure.Persistence;

namespace WhaleDeck.IntegrationTests;

public sealed class NativeImageCleanupTests
{
    [NativePostgresFact]
    public async Task ConfirmedIdsPersistInJobAndAuditDespiteLateResults()
    {
        var connection = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("WHALEDECK_NATIVE_TEST_CONNECTION"));
        if (connection.Database is null || !Regex.IsMatch(connection.Database, @"\Awdv_images_[a-f0-9]{16}\z"))
            throw new InvalidOperationException("Requires an isolated image test database.");
        await using var db = new PlatformDbContext(new DbContextOptionsBuilder<PlatformDbContext>().UseNpgsql(connection.ConnectionString).Options);
        await db.Database.MigrateAsync();
        var image = "sha256:" + new string('a', 64);
        var valid = JsonSerializer.Serialize(new { removed = new[] { image } });
        foreach (var scenario in new[] { "success", "interrupted", "invalid" })
        {
            var job = new OperationJob
            {
                JobType = "containers.prune", ActorSubject = "fixture", State = "Running",
                AgentOperationId = Guid.NewGuid(), IdempotencyKey = Guid.NewGuid().ToString("N")
            };
            db.Add(job);
            await db.SaveChangesAsync();
            var interrupted = scenario == "interrupted";
            var operation = new AgentOperationDto(job.AgentOperationId.Value.ToString("D"),
                interrupted ? "Failed" : "Succeeded", interrupted ? "Failed" : "Completed", 100,
                interrupted ? "IMAGE_CLEANUP_INTERRUPTED" : null, scenario == "invalid" ? """{"other":"private"}""" : valid);
            await Worker.Worker.ApplyAgentState(db, job, operation, default);
            await Worker.Worker.ApplyAgentState(db, job, operation with { State = "Succeeded", ResultJson = """{"removed":[]}""" }, default);
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();
            var stored = await db.OperationJobs.SingleAsync(row => row.Id == job.Id);
            var audit = await db.AuditEvents.SingleAsync(row => row.JobId == job.Id);
            Assert.Equal(scenario == "success" ? "Succeeded" : "Failed", stored.State);
            Assert.Equal(stored.State, audit.Result);
            if (scenario == "invalid")
            {
                Assert.Null(stored.ResultJson);
                Assert.Equal("IMAGE_CLEANUP_RECEIPT_INVALID", stored.ErrorCode);
                Assert.Equal("{}", audit.DetailJson);
            }
            else
            {
                Assert.Contains(image, stored.ResultJson);
                Assert.Contains(image, audit.DetailJson);
            }
        }
    }

    [NativePostgresFact]
    public async Task RejectedPullLeavesTheKeyAvailableForOneCorrectedRequest()
    {
        var connection = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("WHALEDECK_NATIVE_TEST_CONNECTION"));
        if (connection.Database is null || !Regex.IsMatch(connection.Database, @"\Awdv_images_[a-f0-9]{16}\z"))
            throw new InvalidOperationException("Requires an isolated image test database.");
        await using var db = new PlatformDbContext(new DbContextOptionsBuilder<PlatformDbContext>().UseNpgsql(connection.ConnectionString).Options);
        await db.Database.MigrateAsync();
        var service = new OperationService(new JobRepository(db));
        var key = Guid.NewGuid().ToString("N");
        var actor = "pull-" + key;
        Task<JobDto> Submit(string image) => service.EnqueueAsync(actor, key,
            new OperationCommand("containers", "pull", null, key,
                JsonSerializer.Serialize(new { resourceId = (string?)null, parameters = new { image }, planHash = (string?)null }),
                null, false), default);

        var initial = await db.OutboxMessages.CountAsync();
        await Assert.ThrowsAsync<ArgumentException>(() => Submit("team//app:v1"));
        Assert.False(await db.OperationJobs.AnyAsync(job => job.ActorSubject == actor));
        Assert.False(await db.AuditEvents.AnyAsync(row => row.ActorSubject == actor));
        Assert.Equal(initial, await db.OutboxMessages.CountAsync());

        var accepted = await Submit("team/app:v1");
        db.ChangeTracker.Clear();
        Assert.Equal(accepted.Id, (await Submit("team/app:v1")).Id);
        var audit = await db.AuditEvents.SingleAsync(row => row.ActorSubject == actor);
        Assert.Equal("Accepted", audit.Result);
        Assert.Equal(accepted.Id, audit.JobId);
        Assert.Equal(initial + 1, await db.OutboxMessages.CountAsync());
    }

    [NativePostgresFact]
    public async Task ImageReceiptMustMatchTheRequestedTagAndSource()
    {
        var connection = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("WHALEDECK_NATIVE_TEST_CONNECTION"));
        if (connection.Database is null || !Regex.IsMatch(connection.Database, @"\Awdv_images_[a-f0-9]{16}\z"))
            throw new InvalidOperationException("Requires an isolated image test database.");
        await using var db = new PlatformDbContext(new DbContextOptionsBuilder<PlatformDbContext>().UseNpgsql(connection.ConnectionString).Options);
        await db.Database.MigrateAsync();
        var image = "sha256:" + new string('a', 64);
        const string target = "ghcr.io/team/app:v1";
        var digest = "sha256:" + new string('d', 64);
        foreach (var action in new[] { "image-build", "image-push", "image-tag", "pull" })
        foreach (var scenario in new[] { "success", "tag", "image", "invalid", "extra", "failure", "canceled" })
        {
            var build = action == "image-build";
            var tag = action == "image-tag";
            var pull = action == "pull";
            var job = new OperationJob
            {
                JobType = "containers." + action, ActorSubject = "fixture", State = "Running",
                RequestJson = pull
                    ? JsonSerializer.Serialize(new { resourceId = (string?)null, parameters = new { image = target } })
                    : JsonSerializer.Serialize(new { resourceId = build ? "build:demo:" + digest[7..] : "image:" + image, parameters = new { target } }),
                AgentOperationId = Guid.NewGuid(), IdempotencyKey = Guid.NewGuid().ToString("N")
            };
            db.Add(job);
            await db.SaveChangesAsync();
            var receipt = new Dictionary<string, string>
            {
                ["target"] = scenario == "tag" ? target + "2" : target,
                ["imageId"] = scenario == "image" ? (build || pull ? "invalid" : digest) : image,
                [build ? "contextSha256" : "digest"] = scenario == "invalid" ? image[7..] : build ? digest[7..] : digest
            };
            if ((tag || pull) && scenario != "invalid") receipt.Remove("digest");
            if (scenario == "extra") receipt.Add("extra", "private");
            var state = scenario switch { "failure" => "Failed", "canceled" => "Canceled", _ => "Succeeded" };
            var failed = pull ? "IMAGE_PULL_NOT_CONFIRMED" : build ? "IMAGE_BUILD_FAILED" : tag ? "IMAGE_TAG_NOT_CONFIRMED" : "IMAGE_PUSH_NOT_CONFIRMED";
            var invalid = pull ? "IMAGE_PULL_RECEIPT_INVALID" : build ? "IMAGE_BUILD_RECEIPT_INVALID" : tag ? "IMAGE_TAG_RECEIPT_INVALID" : "IMAGE_PUSH_RECEIPT_INVALID";
            var phase = build && scenario == "failure" ? "BuildStep:COPY:2/4" : state;
            var operation = new AgentOperationDto(job.AgentOperationId.Value.ToString("D"), state, phase, 100,
                scenario == "failure" ? failed : null, JsonSerializer.Serialize(receipt));
            if (build)
            {
                await Worker.Worker.ApplyAgentState(db, job, operation with
                {
                    State = "Running", Phase = "Building", ProgressPercent = 30, ErrorCode = null, ResultJson = null
                }, default);
                await db.SaveChangesAsync();
                Assert.Equal("Building", job.Phase);
                await Worker.Worker.ApplyAgentState(db, job, operation with
                {
                    State = "Running", Phase = "BuildStep:RUN:1/4", ProgressPercent = 30, ErrorCode = null, ResultJson = null
                }, default);
                await db.SaveChangesAsync();
                Assert.Equal("BuildStep:RUN:1/4", job.Phase);
                Assert.Equal<short?>(30, job.ProgressPercent);
                Assert.Null(job.ResultJson);
                Assert.False(await db.AuditEvents.AnyAsync(row => row.JobId == job.Id));
            }
            var service = new OperationService(new JobRepository(db));
            if (build && scenario is "success" or "failure" or "canceled")
            {
                await service.CancelAsync(job.Id, "fixture", default);
                var version = job.Version;
                await service.CancelAsync(job.Id, "fixture", default);
                Assert.Equal(version, job.Version);
                Assert.Equal("Running", job.State);
                Assert.Equal("CancelRequested", (await service.FindAsync(job.Id, default))!.State);
                var binding = JsonSerializer.Serialize(new { jobId = job.Id });
                Assert.Single(await db.OutboxMessages.Where(row => row.MessageType == "OperationCancellationRequested" &&
                    EF.Functions.JsonContains(row.PayloadJson, binding)).ToListAsync());
            }
            await Worker.Worker.ApplyAgentState(db, job, operation, default);
            await Worker.Worker.ApplyAgentState(db, job, operation with { State = "Succeeded", ResultJson = "{}" }, default);
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();
            var stored = await db.OperationJobs.SingleAsync(row => row.Id == job.Id);
            var audit = await db.AuditEvents.SingleAsync(row => row.JobId == job.Id);
            Assert.Equal(scenario switch { "success" => "Succeeded", "canceled" => "Canceled", _ => "Failed" }, stored.State);
            Assert.Equal(stored.State, audit.Result);
            if (build)
            {
                Assert.Equal(stored.State, (await service.FindAsync(job.Id, default))!.State);
                var phases = await db.OperationJobEvents.Where(e => e.JobId == job.Id).OrderBy(e => e.Sequence)
                    .Select(e => e.Phase).ToListAsync();
                Assert.Equal(["Building", "BuildStep:RUN:1/4", stored.Phase], phases);
                if (scenario == "failure") Assert.Equal("BuildStep:COPY:2/4", stored.Phase);
            }
            if (scenario == "success")
            {
                var expected = JsonSerializer.SerializeToElement(receipt);
                var visible = (await service.FindAsync(job.Id, default))!.ResultJson;
                foreach (var json in new[] { stored.ResultJson, audit.DetailJson, visible })
                {
                    Assert.NotNull(json);
                    Assert.True(JsonElement.DeepEquals(expected, JsonSerializer.Deserialize<JsonElement>(json)));
                }
            }
            else
            {
                Assert.Null(stored.ResultJson);
                Assert.Equal(scenario switch { "failure" => failed, "canceled" => null, _ => invalid }, stored.ErrorCode);
                Assert.Equal("{}", audit.DetailJson);
            }
        }
    }
}
