using System.Reflection;
using Grpc.Core;
using Microsoft.Extensions.Logging.Abstractions;
using WhaleDeck.Application.Abstractions;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using WhaleDeck.Application.Models;
using WhaleDeck.Application.Services;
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
        source.ResultJson = valid;
        await db.SaveChangesAsync();
        await CheckTrialAsync(db, resource, record);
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

    private static async Task CheckTrialAsync(PlatformDbContext db, ManagedResource app, BackupRecord record)
    {
        var trial = new ApplicationRestoreTrial(record.Id, record.JobId, record.Checksum!, 123);
        var parameters = new Dictionary<string, string>
        {
            ["recordId"] = trial.RecordId.ToString(), ["backupId"] = trial.BackupId.ToString("N"),
            ["checksum"] = trial.Checksum, ["archiveBytes"] = "123"
        };
        var repository = new ApplicationBackupExportRepository(db);
        var service = new OperationService(new JobRepository(db), repository);
        Task<bool> Allowed() => service.CanRehearseAsync(app.ExternalId, parameters, default);
        var planHash = new string('b', 64);
        var command = new OperationCommand("applications", ApplicationRestoreTrial.Action, app.ExternalId,
            Guid.NewGuid().ToString("N"), JsonSerializer.Serialize(new { resourceId = app.ExternalId, parameters, planHash }),
            planHash, true);
        Task<JobDto> Submit(OperationCommand request, string actor = "fixture") =>
            service.EnqueueAsync(actor, "trial", request, default);
        Assert.False(await Allowed());
        record.CompletedAtUtc = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync();
        Assert.True(await Allowed());
        record.ExpiresAtUtc = DateTimeOffset.UtcNow.AddSeconds(-1);
        await db.SaveChangesAsync();
        Assert.False(await Allowed());
        await Assert.ThrowsAsync<InvalidOperationException>(() => Submit(command));
        record.ExpiresAtUtc = null;
        await db.SaveChangesAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() => Submit(command with { Confirmed = false }));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Submit(command with { PlanHash = null }));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Submit(command with { PlanHash = new string('a', 64) }));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Submit(command, "system:backup-policy"));
        Assert.False(await db.OperationJobs.AnyAsync(row => row.JobType == ApplicationRestoreTrial.JobType));
        var history = new GovernanceService(new GovernanceRepository(db));
        async Task<JobDto?> Latest(string subject = "fixture") =>
            (await history.ListBackupRecordsAsync(app.ExternalId, 100, default, subject)).Single().LatestTrial;
        Assert.Null(await Latest());
        var valid = trial.Receipt(4, 1024, 1);
        foreach (var scenario in new[] { "wrong-id", "wrong-backup", "canceled", "success" })
        {
            var request = command with { IdempotencyKey = Guid.NewGuid().ToString("N") };
            var queued = await Submit(request);
            Assert.Equal(queued.Id, (await Submit(request)).Id);
            Assert.Equal("Queued", queued.State);
            Assert.Null(queued.ResultJson);
            Assert.Equal(queued.Id, (await Latest())?.Id);
            Assert.Null(await Latest("other-admin"));
            db.ChangeTracker.Clear();
            var job = await db.OperationJobs.SingleAsync(item => item.Id == queued.Id);
            Assert.False(await db.BackupRecords.AnyAsync(item => item.JobId == job.Id));
            Assert.Equal("Accepted", (await db.AuditEvents.SingleAsync(item => item.JobId == job.Id)).Result);
            job.AgentOperationId = job.Id;
            job.State = "Running";
            job.Version++;
            await db.SaveChangesAsync();
            if (scenario == "canceled")
            {
                var before = await db.OutboxMessages.CountAsync(row => row.MessageType == "OperationCancellationRequested");
                await service.CancelAsync(job.Id, "fixture", default);
                await service.CancelAsync(job.Id, "fixture", default);
                Assert.Equal(before + 1, await db.OutboxMessages.CountAsync(row => row.MessageType == "OperationCancellationRequested"));
                Assert.Equal("Running", (await db.OperationJobs.AsNoTracking().SingleAsync(row => row.Id == job.Id)).State);
                Assert.Equal("CancelRequested", (await Latest())?.State);
                Assert.Equal("CancelRequested", (await service.FindAsync(job.Id, default))?.State);
                Assert.Equal("CancelRequested", (await service.ListAsync(100, default)).Single(row => row.Id == job.Id).State);
            }
            var operation = new AgentOperationDto(job.Id.ToString(), "Succeeded", "Completed", 100, null, valid);
            var first = scenario switch
            {
                "wrong-id" => operation with { OperationId = Guid.NewGuid().ToString() },
                "wrong-backup" => operation with { ResultJson = (trial with { BackupId = Guid.NewGuid() }).Receipt(4, 1024, 1) },
                "canceled" => operation with { State = "Canceled", Phase = "Canceled" },
                _ => operation
            };
            await Worker.Worker.ApplyAgentState(db, job, first, default);
            await Worker.Worker.ApplyAgentState(db, job, operation, default);
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();
            var saved = await db.OperationJobs.AsNoTracking().SingleAsync(item => item.Id == job.Id);
            var events = await db.OperationJobEvents.AsNoTracking().Where(item => item.JobId == job.Id)
                .OrderBy(item => item.Sequence).ToListAsync();
            Assert.Equal(2, events.Count);
            Assert.Equal("Queued", events[0].State);
            var evt = events[1];
            var visible = await service.FindAsync(job.Id, default);
            Assert.NotNull(visible);
            Assert.Equal(saved.ResultJson, visible.ResultJson);
            Assert.Equal(scenario switch { "success" => "Succeeded", "canceled" => "Canceled", _ => "Failed" }, saved.State);
            Assert.Equal(saved.State, evt.State);
            var latest = await Latest();
            Assert.NotNull(latest);
            Assert.Equal(saved.Id, latest.Id);
            Assert.Equal(saved.State, latest.State);
            Assert.Equal(scenario == "success" ? valid : null, latest.ResultJson);
            if (scenario == "canceled")
            {
                var retries = new JobRetryService(new JobRepository(db), null!, service);
                Assert.Equal(job.Id, (await retries.GetContextAsync(job.Id, default)).JobId);
                var backup = await db.BackupRecords.SingleAsync(item => item.Id == record.Id);
                backup.ExpiresAtUtc = DateTimeOffset.UtcNow.AddSeconds(-1);
                await db.SaveChangesAsync();
                await Assert.ThrowsAsync<InvalidOperationException>(() => retries.GetContextAsync(job.Id, default));
                await Assert.ThrowsAsync<InvalidOperationException>(() => retries.PlanAsync(job.Id, null, default));
                await Assert.ThrowsAsync<InvalidOperationException>(() => retries.RetryAsync(job.Id, "fixture",
                    "retry", Guid.NewGuid().ToString("N"), planHash, null, true, default));
                backup.ExpiresAtUtc = null;
                await db.SaveChangesAsync();
            }
            if (scenario == "success")
            {
                using var doc = JsonDocument.Parse(saved.ResultJson!);
                Assert.True(doc.RootElement.GetProperty("temporaryFilesRemoved").GetBoolean());
            }
            else Assert.Null(saved.ResultJson);
            Assert.True(await Allowed());
        }

        await CheckMissingTrialAsync(db, command, service, record.Id);
    }

    private static async Task CheckMissingTrialAsync(PlatformDbContext db, OperationCommand command,
        OperationService service, Guid recordId)
    {
        var agent = DispatchProxy.Create<IAgentGateway, TrialProxy>();
        var host = (TrialProxy)agent;
        var identity = DispatchProxy.Create<IIdentityDirectory, TrialProxy>();
        var leases = new ResourceLeaseManager(db);
        Task Dispatch() => Worker.Worker.DispatchOutbox(db, agent, null!, null!, identity, null!, leases,
            "trial-worker", NullLogger.Instance, default);
        Task Observe() => Worker.Worker.ReconcileAgentOperations(db, agent, null!, leases, "trial-worker", default);
        Task<JobDto> Queue() => service.EnqueueAsync("fixture", "trial", command with
            { IdempotencyKey = Guid.NewGuid().ToString("N") }, default);

        var queued = await Queue();
        var job = await db.OperationJobs.SingleAsync(row => row.Id == queued.Id);
        job.AgentOperationId = job.Id;
        job.State = "Running";
        job.Phase = "DispatchingToAgent";
        job.Version++;
        await db.SaveChangesAsync();
        // Worker restarted between saving the handle and sending the original request.
        await Observe();
        Assert.Null(job.CompletedAtUtc);
        await Dispatch();
        Assert.Equal(1, host.Starts);
        Assert.Equal("Waiting", (await service.FindAsync(job.Id, default))?.State);
        host.Error = StatusCode.Unavailable;
        await Observe();
        Assert.Null(job.CompletedAtUtc);
        await service.CancelAsync(job.Id, "fixture", default);
        Assert.Equal("CancelRequested", (await service.FindAsync(job.Id, default))?.State);
        host.Error = StatusCode.DeadlineExceeded;
        await Observe();
        Assert.Null(job.CompletedAtUtc);
        host.Error = StatusCode.NotFound;
        await Observe();
        Assert.Equal("Failed", job.State);
        Assert.Equal("RESTORE_TRIAL_HOST_RECORD_MISSING", job.ErrorCode);
        Assert.Null(job.ResultJson);
        Assert.NotNull(job.CompletedAtUtc);
        Assert.False(await db.ResourceOperationLeases.AnyAsync(row => row.JobId == job.Id));

        var next = await Queue();
        var original = await db.BackupRecords.SingleAsync(row => row.Id == recordId);
        original.ExpiresAtUtc = DateTimeOffset.UtcNow.AddMinutes(-1);
        await db.SaveChangesAsync();
        await Dispatch();
        Assert.Equal("RESTORE_TRIAL_SOURCE_UNAVAILABLE", (await service.FindAsync(next.Id, default))?.ErrorCode);
        Assert.False(await db.ResourceOperationLeases.AnyAsync(row => row.JobId == next.Id));
        Assert.Equal(1, host.Starts);
        original.ExpiresAtUtc = null;
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
    }

    public class TrialProxy : DispatchProxy
    {
        public StatusCode Error { get; set; } = StatusCode.NotFound;
        public int Starts { get; private set; }
        protected override object Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod?.Name == nameof(IIdentityDirectory.ResolveCurrentAsync))
                return Task.FromResult(new CurrentUserDto("fixture", null, [], true, DateTimeOffset.UtcNow.AddMinutes(1)));
            if (targetMethod?.Name == nameof(IAgentGateway.ExecuteAsync))
            {
                Starts++;
                return Task.FromResult(new AgentOperationDto(((Guid)args![5]!).ToString(), "Queued", "Queued", 0, null, null));
            }
            if (targetMethod?.Name is nameof(IAgentGateway.GetOperationAsync) or nameof(IAgentGateway.CancelOperationAsync))
                throw new RpcException(new Status(Error, "fixture"));
            throw new NotSupportedException();
        }
    }
}
