using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using WhaleDeck.Application.Models;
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
    public async Task PushReceiptMustMatchTheRequestedTagAndImage()
    {
        var connection = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("WHALEDECK_NATIVE_TEST_CONNECTION"));
        if (connection.Database is null || !Regex.IsMatch(connection.Database, @"\Awdv_images_[a-f0-9]{16}\z"))
            throw new InvalidOperationException("Requires an isolated image test database.");
        await using var db = new PlatformDbContext(new DbContextOptionsBuilder<PlatformDbContext>().UseNpgsql(connection.ConnectionString).Options);
        await db.Database.MigrateAsync();
        var image = "sha256:" + new string('a', 64);
        const string target = "ghcr.io/team/app:v1";
        var digest = "sha256:" + new string('d', 64);
        foreach (var scenario in new[] { "success", "tag", "image", "invalid", "extra", "failure" })
        {
            var job = new OperationJob
            {
                JobType = "containers.image-push", ActorSubject = "fixture", State = "Running",
                RequestJson = JsonSerializer.Serialize(new { resourceId = "image:" + image, parameters = new { target } }),
                AgentOperationId = Guid.NewGuid(), IdempotencyKey = Guid.NewGuid().ToString("N")
            };
            db.Add(job);
            await db.SaveChangesAsync();
            var receipt = new Dictionary<string, string>
            {
                ["target"] = scenario == "tag" ? target + "2" : target,
                ["imageId"] = scenario == "image" ? digest : image,
                ["digest"] = scenario == "invalid" ? "bad" : digest
            };
            if (scenario == "extra") receipt.Add("extra", "private");
            var state = scenario == "failure" ? "Failed" : "Succeeded";
            var operation = new AgentOperationDto(job.AgentOperationId.Value.ToString("D"), state, state, 100,
                scenario == "failure" ? "IMAGE_PUSH_NOT_CONFIRMED" : null, JsonSerializer.Serialize(receipt));
            await Worker.Worker.ApplyAgentState(db, job, operation, default);
            await Worker.Worker.ApplyAgentState(db, job, operation with { State = "Succeeded", ResultJson = "{}" }, default);
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();
            var stored = await db.OperationJobs.SingleAsync(row => row.Id == job.Id);
            var audit = await db.AuditEvents.SingleAsync(row => row.JobId == job.Id);
            Assert.Equal(scenario == "success" ? "Succeeded" : "Failed", stored.State);
            Assert.Equal(stored.State, audit.Result);
            if (scenario == "success")
            {
                Assert.Contains(digest, stored.ResultJson);
                Assert.Contains(target, audit.DetailJson);
            }
            else
            {
                Assert.Null(stored.ResultJson);
                Assert.Equal(scenario == "failure" ? "IMAGE_PUSH_NOT_CONFIRMED" : "IMAGE_PUSH_RECEIPT_INVALID", stored.ErrorCode);
                Assert.Equal("{}", audit.DetailJson);
            }
        }
    }
}
