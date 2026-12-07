using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using WhaleDeck.Application.Development;
using WhaleDeck.Application.Models;
using WhaleDeck.Domain.Entities;
using WhaleDeck.Infrastructure.Identity;
using WhaleDeck.Infrastructure.Persistence;

namespace WhaleDeck.IntegrationTests.Security;

public sealed partial class ContainerUploadHttpTests
{
    internal static async Task AdmitWorkspaceSessionsInPostgres(DbContextOptions<PlatformDbContext> options)
    {
        const string owner = "developer-subject";
        const string origin = "http://127.0.0.1:8787";
        const string otherOrigin = "http://127.0.0.1:8080";
        var token = CancellationToken.None;
        var clock = new WorkspaceRunClock();
        var identity = new WorkspaceReportHttpFixture();
        var logins = new MemoryBffSessionStorage(clock);
        var actor = new TerminalActor(owner, null, [], new string('A', 64), "workspace-session-native", null);
        var otherLogin = actor with { LoginBinding = new string('B', 64) };
        var administrator = actor with { Subject = "admin-subject", LoginBinding = new string('C', 64) };
        ReadOnlyMemory<byte> testTicket = new byte[] { 1 };
        foreach (var user in new[] { actor, otherLogin, administrator })
            Assert.True(await logins.CreateAsync(user.LoginBinding, user.Subject,
                testTicket, clock.GetUtcNow().AddHours(1), token));

        await using var db = new PlatformDbContext(options);
        var original = await db.DevelopmentWorkspaces.AsNoTracking().SingleAsync(row =>
            row.OwnerSubject == owner && row.State == WorkspaceStorageAllocation.Allocated &&
            (row.Slug == "beta" || row.Slug == "gamma"), token);
        var workspaceId = Guid.NewGuid();
        var foreignWorkspaceId = Guid.NewGuid();
        db.DevelopmentWorkspaces.AddRange(Clone(workspaceId, owner, "session-native"),
            Clone(foreignWorkspaceId, administrator.Subject, "session-native-admin"));
        await db.SaveChangesAsync(token);
        var policy = new WorkspaceRegistrationPolicy
        {
            StorageRootIds = [original.StorageRootId], CreateGroupIds = [identity.Group]
        };
        var target = new WorkspaceSessionTarget(workspaceId, "terminal", "shell", Guid.NewGuid(), null, origin);
        var expired = await Use(sessions => sessions.IssueAsync(actor, target, token));
        clock.Advance(31);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Use(sessions =>
            sessions.ClaimAsync(actor, target, origin, expired.SessionId, expired.Ticket, token)));

        var grant = await Use(sessions => sessions.IssueAsync(actor, target, token));
        var stored = await db.WorkspaceSessions.AsNoTracking().SingleAsync(row => row.Id == grant.SessionId, token);
        Assert.Equal("Issued", stored.State);
        Assert.NotEqual(grant.Ticket, stored.GrantSha256);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Use(sessions =>
            sessions.ClaimAsync(actor, target, otherOrigin, grant.SessionId, grant.Ticket, token)));
        await Assert.ThrowsAsync<KeyNotFoundException>(() => Use(sessions =>
            sessions.ClaimAsync(otherLogin, target, origin, grant.SessionId, grant.Ticket, token)));
        await Assert.ThrowsAsync<KeyNotFoundException>(() => Use(sessions =>
            sessions.ClaimAsync(administrator, target, origin, grant.SessionId, grant.Ticket, token)));
        var otherInstance = target with { InstanceId = Guid.NewGuid() };
        await Assert.ThrowsAsync<InvalidOperationException>(() => Use(sessions =>
            sessions.ClaimAsync(actor, otherInstance, origin, grant.SessionId, grant.Ticket, token)));

        // A persisted target update alone cannot make the original ticket usable for a new instance.
        await db.WorkspaceSessions.Where(row => row.Id == grant.SessionId).ExecuteUpdateAsync(
            change => change.SetProperty(row => row.InstanceId, otherInstance.InstanceId), token);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Use(sessions =>
            sessions.ClaimAsync(actor, otherInstance, origin, grant.SessionId, grant.Ticket, token)));
        await db.WorkspaceSessions.Where(row => row.Id == grant.SessionId).ExecuteUpdateAsync(
            change => change.SetProperty(row => row.InstanceId, target.InstanceId), token);
        Assert.Single(await Task.WhenAll(TryClaim(), TryClaim()), granted => granted);
        Assert.NotNull(await Use(sessions => sessions.RenewAsync(actor, target, origin, grant.SessionId, token)));
        identity.LiveMembership = false;
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Use(sessions =>
            sessions.RenewAsync(actor, target, origin, grant.SessionId, token)));
        identity.LiveMembership = true;
        await logins.RemoveAsync(actor.LoginBinding, null, token);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Use(sessions =>
            sessions.RenewAsync(actor, target, origin, grant.SessionId, token)));
        await Use(async sessions => { await sessions.CloseAsync(actor, workspaceId, grant.SessionId, WorkspaceSessions.Revoked, token); return true; });
        Assert.Equal(WorkspaceSessions.Revoked, (await db.WorkspaceSessions.AsNoTracking().SingleAsync(row => row.Id == grant.SessionId, token)).CloseCode);

        var run = new OperationJob
        {
            ActorSubject = owner, JobType = WorkspaceRuns.JobType, ResourceId = workspaceId, State = "Running",
            IdempotencyKey = Guid.NewGuid().ToString("D"), StartedAtUtc = clock.GetUtcNow()
        };
        db.OperationJobs.Add(run);
        db.WorkspaceRunIntents.Add(new WorkspaceRunIntent
        {
            Id = run.Id, WorkspaceId = workspaceId, Runtime = "node", Task = "test", LoginBinding = otherLogin.LoginBinding,
            SnapshotJson = "{}", AvailableAtUtc = clock.GetUtcNow()
        });
        await db.SaveChangesAsync(token);
        var debug = target with { Kind = "debug", RunId = run.Id, Name = "node-debugger" };
        await Assert.ThrowsAsync<InvalidOperationException>(() => Use(sessions =>
            sessions.IssueAsync(administrator, debug with { WorkspaceId = foreignWorkspaceId }, token)));
        var debugging = await Use(sessions => sessions.IssueAsync(otherLogin, debug, token));
        await Use(sessions => sessions.ClaimAsync(otherLogin, debug, origin, debugging.SessionId, debugging.Ticket, token));
        run.CancelRequestedAtUtc = clock.GetUtcNow();
        await db.SaveChangesAsync(token);
        Assert.Null(await Use(sessions => sessions.RenewAsync(otherLogin, debug, origin, debugging.SessionId, token)));
        await Use(async sessions => { await sessions.CloseAsync(otherLogin, workspaceId, debugging.SessionId, WorkspaceSessions.Revoked, token); return true; });
        run.State = "Canceled";
        run.ResultJson = "{}";
        run.CompletedAtUtc = clock.GetUtcNow();
        await db.WorkspaceRunIntents.Where(row => row.Id == run.Id).ExecuteUpdateAsync(change =>
            change.SetProperty(row => row.FinishedAtUtc, clock.GetUtcNow()), token);
        await db.SaveChangesAsync(token);

        var disconnected = await Use(sessions => sessions.IssueAsync(otherLogin, target, token));
        await Use(sessions => sessions.ClaimAsync(otherLogin, target, origin, disconnected.SessionId, disconnected.Ticket, token));
        clock.Advance(21);
        Assert.Null(await Use(sessions => sessions.RenewAsync(otherLogin, target, origin, disconnected.SessionId, token)));

        var admissions = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => TryIssue()));
        Assert.Equal(4, admissions.Count(item => item is not null));
        var live = admissions.First(item => item is not null)!;
        await Use(sessions => sessions.ClaimAsync(otherLogin, target, origin, live.SessionId, live.Ticket, token));
        var workspace = (await new DevelopmentWorkspaceRegistry(db).FindAsync(workspaceId, owner, token))!;
        var stopPlan = WorkspaceLifecycle.BuildPlan(workspace, new(workspaceId, "stop", workspace.LifecycleVersion,
            WorkspaceLifecycle.Active, new string('a', 64), new string('b', 64)));
        await new WorkspaceLifecycleRepository(db, clock).AdmitAsync(otherLogin, workspace, Guid.NewGuid(),
            new("stop", stopPlan.PlanSha256), stopPlan, token);
        var all = await db.WorkspaceSessions.AsNoTracking().Where(row => row.WorkspaceId == workspaceId).ToArrayAsync(token);
        Assert.Equal(8, all.Length);
        Assert.All(all, row =>
        {
            Assert.Equal("Closed", row.State);
            Assert.Equal(WorkspaceSessions.Revoked, row.CloseCode);
            Assert.Null(row.LeaseUntilUtc);
        });
        await Assert.ThrowsAsync<InvalidOperationException>(() => Use(sessions =>
            sessions.RenewAsync(otherLogin, target, origin, live.SessionId, token)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Use(sessions => sessions.IssueAsync(otherLogin, target, token)));
        var downgrade = await Assert.ThrowsAsync<PostgresException>(() =>
            db.GetService<IMigrator>().MigrateAsync("20261207084402_DevelopmentWorkspaceSourceMergePublication", token));
        Assert.Equal("workspace_session_history_present", downgrade.MessageText);
        // A later migration can already be removed when the older history guard rejects the downgrade.
        await db.Database.MigrateAsync(token);
        Assert.Equal(all.Length, await db.WorkspaceSessions.CountAsync(row => row.WorkspaceId == workspaceId, token));
        Console.WriteLine("INBOX_PHASE=workspace-session-real-postgres-origin-instance-one-use-grant-run-stop-and-history");

        DevelopmentWorkspaceRecord Clone(Guid id, string subject, string slug) => new()
        {
            Id = id, Slug = slug, OwnerSubject = subject, State = original.State, Version = original.Version,
            StorageRootId = original.StorageRootId, CpuMillis = original.CpuMillis, MemoryMiB = original.MemoryMiB, DiskMiB = original.DiskMiB,
            EnvironmentJson = original.EnvironmentJson, EnvironmentSha256 = original.EnvironmentSha256,
            CreatedAtUtc = original.CreatedAtUtc, RegistrationKey = Guid.NewGuid(), RequestSha256 = original.RequestSha256,
            StoragePlanSha256 = original.StoragePlanSha256, StorageAllocationStartedAtUtc = original.StorageAllocationStartedAtUtc,
            StorageAllocatedAtUtc = original.StorageAllocatedAtUtc
        };

        async Task<T> Use<T>(Func<WorkspaceSessions, Task<T>> action)
        {
            await using var context = new PlatformDbContext(options);
            var registry = new DevelopmentWorkspaceRegistry(context);
            var auth = new WorkspaceReportAuthorization(identity, logins, identity, clock, registry, policy);
            var runs = new WorkspaceRuns(new DevelopmentWorkspaces(auth, registry, policy, clock),
                registry, policy, new WorkspaceRunRepository(context, clock, policy));
            return await action(new WorkspaceSessions(runs, new WorkspaceSessionRepository(context, clock), clock));
        }

        async Task<bool> TryClaim()
        {
            try { await Use(sessions => sessions.ClaimAsync(actor, target, origin, grant.SessionId, grant.Ticket, token)); return true; }
            catch (InvalidOperationException error) when (error.Message == "WORKSPACE_SESSION_TICKET_USED_OR_EXPIRED") { return false; }
        }

        async Task<WorkspaceSessionGrant?> TryIssue()
        {
            try { return await Use(sessions => sessions.IssueAsync(otherLogin, target, token)); }
            catch (InvalidOperationException error) when (error.Message == "WORKSPACE_SESSION_LIMIT") { return null; }
        }
    }
}
