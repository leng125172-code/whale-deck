using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using WhaleDeck.Application.Development;
using WhaleDeck.Infrastructure.Persistence;

namespace WhaleDeck.IntegrationTests.Security;

public sealed partial class ContainerUploadHttpTests
{
    private static async Task RaceRestoreLeasesAsync(DbContextOptions<PlatformDbContext> options,
        WorkspaceArchiveClaim original, Guid archiveId)
    {
        var clock = new WorkspaceRunClock();
        await using var first = new PlatformDbContext(options);
        await using var second = new PlatformDbContext(options);
        WorkspaceRestoreRepository Queue(PlatformDbContext db)
        {
            var lifecycle = new WorkspaceLifecycleRepository(db, clock);
            return new(db, clock, lifecycle, new WorkspaceArchiveRepository(db, clock, lifecycle));
        }

        var a = Queue(first);
        var b = Queue(second);
        var key = Guid.NewGuid();
        var request = await a.BeginAsync(original.Actor, original.Workspace, archiveId, key, default);
        Assert.Equal(request, await b.BeginAsync(original.Actor, original.Workspace, archiveId, key, default));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            b.BeginAsync(original.Actor, original.Workspace, archiveId, Guid.NewGuid(), default));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new WorkspaceLifecycleRepository(second, clock).RequireIdleAsync(original.Workspace.Id, default));

        var blocked = await Assert.ThrowsAsync<PostgresException>(() => second.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE development_workspaces SET lifecycle_state='Active', lifecycle_version=3 WHERE id={original.Workspace.Id}"));
        Assert.Equal("ck_workspace_restore_not_settled", blocked.ConstraintName);

        var claims = await Task.WhenAll(a.ClaimAsync(default), b.ClaimAsync(default));
        var old = Assert.Single(claims.OfType<WorkspaceRestoreLease>());
        Assert.Equal(request.TaskId, old.Claim.Reference.TaskId);
        Assert.Equal(WorkspaceRestoreAction.Submit, old.Claim.Action);
        clock.Advance(60);
        Assert.True(await a.RenewAsync(old, default));
        clock.Advance(40);
        Assert.Null(await b.ClaimAsync(default));
        clock.Advance(51);
        Assert.False(await a.RenewAsync(old, default));
        var current = Assert.IsType<WorkspaceRestoreLease>(await b.ClaimAsync(default));
        Assert.NotEqual(old.Lease, current.Lease);
        Assert.Equal(old.Claim.Reference, current.Claim.Reference);

        // No Agent runs here. Exercise persistence with a fixture receipt.
        var receipt = new WorkspaceRestoreAcknowledgement(current.Claim.Reference with { RequestSha256 = new string('a', 64) },
            new string('b', 64), WorkspaceRestoreAction.Submit);
        Assert.False(await a.RecordAsync(old, receipt, default));
        Assert.False(await a.DeferAsync(old, WorkspaceRestoreDelay.AuthorizationRequired, default));
        Assert.True(await b.RecordAsync(current, receipt, default));
        Assert.False(await b.RecordAsync(current, receipt, default));
        var run = Assert.IsType<WorkspaceRestoreLease>(await a.ClaimAsync(default));
        Assert.Equal(receipt.Reference, run.Claim.Reference);
        Assert.Equal(receipt.SubmissionSha256, run.Claim.SubmissionSha256);
        Assert.Equal(WorkspaceRestoreAction.Run, run.Claim.Action);
        Assert.True(await a.DeferAsync(run, WorkspaceRestoreDelay.Interrupted, default));
        clock.Advance(300);
        Assert.Null(await b.ClaimAsync(default));
        var paused = await second.WorkspaceRestoreIntents.AsNoTracking().SingleAsync(row => row.Id == request.TaskId);
        Assert.Equal("Interrupted", paused.Phase);
        Assert.Null(paused.Lease);
        Assert.Null(paused.FinishedAtUtc);
        var rollback = await Assert.ThrowsAsync<PostgresException>(() =>
            second.GetService<IMigrator>().MigrateAsync("20261216014704_WorkspaceArchiveHistory"));
        Assert.Equal("workspace_restore_history_present", rollback.MessageText);
        // Remove only the synthetic intent before the archive fixture changes epoch.
        Assert.Equal(1, await second.WorkspaceRestoreIntents.Where(row => row.Id == request.TaskId &&
            row.WorkspaceId == original.Workspace.Id && row.Phase == "Interrupted").ExecuteDeleteAsync());
    }
}
