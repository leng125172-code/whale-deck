using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using WhaleDeck.Application.Models;
using WhaleDeck.Domain.Entities;
using WhaleDeck.Infrastructure.Persistence;

namespace WhaleDeck.IntegrationTests;

public sealed class NativeApplicationBackupVerificationTests
{
    [NativePostgresFact]
    public async Task WorkerRechecksOriginalBeforePersistingSuccessAndRejectsStaleOrLateResults()
    {
        var connection = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("WHALEDECK_NATIVE_TEST_CONNECTION"));
        if (connection.Database is null || !Regex.IsMatch(connection.Database, "^wdv_backup_[a-f0-9]{16}$"))
            throw new InvalidOperationException("Requires an isolated verification database.");
        await using var db = new PlatformDbContext(new DbContextOptionsBuilder<PlatformDbContext>().UseNpgsql(connection.ConnectionString).Options);
        await db.Database.MigrateAsync();
        var resource = new ManagedResource
        {
            ResourceType = "ComposeApplication", ExternalId = "application:demo",
            DisplayName = "Demo", ProtectionLevel = "Managed", Source = "Validation"
        };
        var source = new OperationJob
        {
            JobType = "applications.backup", ActorSubject = "fixture", State = "Succeeded",
            ResourceId = resource.Id, IdempotencyKey = Guid.NewGuid().ToString("N")
        };
        var id = source.Id.ToString("N");
        var record = new BackupRecord
        {
            JobId = source.Id, InstanceResourceId = resource.Id, Status = "Succeeded",
            SizeBytes = 123, RelativePath = $"demo/{id}.tar.gz", VerifiedAtUtc = DateTimeOffset.UtcNow,
            Checksum = new string('a', 64), ChecksumAlgorithm = "SHA256"
        };
        db.AddRange(resource, source, record);
        await db.SaveChangesAsync();
        string Result(string checksum) => JsonSerializer.Serialize(new
        {
            backupId = id, slug = "demo", relativePath = record.RelativePath, verified = true,
            sizeBytes = 123, checksumAlgorithm = "SHA256", checksum
        });
        var valid = Result(record.Checksum);
        var invalid = Result(new string('b', 64));
        foreach (var result in new[] { invalid, null, valid })
        {
            var job = new OperationJob
            {
                JobType = "applications.verify-backup", ActorSubject = "fixture", State = "Running",
                ResourceId = resource.Id, IdempotencyKey = Guid.NewGuid().ToString("N"),
                RequestJson = JsonSerializer.Serialize(new { resourceId = resource.ExternalId, parameters = new { backupId = id } }),
                ResultJson = valid
            };
            db.OperationJobs.Add(job);
            await db.SaveChangesAsync();
            var operation = new AgentOperationDto(Guid.NewGuid().ToString("D"), "Succeeded", "Completed", 100, null, result);
            await Worker.Worker.ApplyAgentState(db, job, operation, CancellationToken.None);
            await Worker.Worker.ApplyAgentState(db, job, operation with { ResultJson = result == valid ? invalid : valid }, CancellationToken.None);
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();
            var stored = await db.BackupRecords.AsNoTracking().SingleAsync(x => x.Id == record.Id);
            var completed = await db.OperationJobs.AsNoTracking().SingleAsync(x => x.Id == job.Id);
            var evt = await db.OperationJobEvents.AsNoTracking().SingleAsync(x => x.JobId == job.Id);
            Assert.Equal(result == valid ? "Succeeded" : "Failed", completed.State);
            Assert.Equal(completed.State, evt.State);
            Assert.Equal(result == valid, stored.VerifiedAtUtc.HasValue);
            Assert.Equal(result == valid ? null : "APPLICATION_BACKUP_VERIFICATION_FAILED", stored.ErrorCode);
            Assert.Equal(stored.ErrorCode, completed.ErrorCode);
            Assert.Equal(record.Checksum, stored.Checksum);
            if (result != valid) Assert.Null(completed.ResultJson);
        }
    }
}
