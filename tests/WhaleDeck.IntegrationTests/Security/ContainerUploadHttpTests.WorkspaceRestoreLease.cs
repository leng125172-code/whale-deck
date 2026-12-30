using System.Net;
using System.Net.Http.Json;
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
        WorkspaceArchiveClaim original, Guid archiveId, WorkspaceRunClock clock, HttpClient owner,
        HttpClient admin, HttpClient outsider, string ownerCsrf, string adminCsrf, string digest)
    {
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
        var url = $"/api/v1/development/workspaces/{original.Workspace.Id:D}/archives/{archiveId:D}/restores";
        var input = new WorkspaceRestoreBegin(2, digest, true);
        static async Task<HttpResponseMessage> Post(HttpClient client, string path, string? csrf, object body, Guid? key = null)
        {
            using var message = Write(client, HttpMethod.Post, path, csrf, JsonContent.Create(body), key?.ToString("D"));
            return await client.SendAsync(message);
        }
        using (var denied = await Post(outsider, url, await Csrf(outsider), input, key))
            Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        using (var denied = await Post(owner, url, null, input, key))
            Assert.Equal(HttpStatusCode.BadRequest, denied.StatusCode);
        using (var noKey = await Post(owner, url, ownerCsrf, input))
            Assert.Equal(HttpStatusCode.BadRequest, noKey.StatusCode);
        using (var invalid = await Post(owner, url, ownerCsrf, input with { Confirmed = false }, key))
            Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        using (var wrong = await Post(owner, url, ownerCsrf, input with { ExpectedEpoch = 4 }, key))
            Assert.Equal(HttpStatusCode.Conflict, wrong.StatusCode);
        using (var injected = await Post(owner, url, ownerCsrf,
            new { input.ExpectedEpoch, input.Confirmed, input.ReceiptSha256, path = "/tmp" }, key))
            Assert.Equal(HttpStatusCode.BadRequest, injected.StatusCode);
        using var created = await Post(owner, url, ownerCsrf, input, key);
        Assert.Equal(HttpStatusCode.Accepted, created.StatusCode);
        Assert.True(created.Headers.CacheControl?.NoStore);
        var request = (await created.Content.ReadFromJsonAsync<WorkspaceRestoreView>())!;
        var taskPath = $"{url}/{request.TaskId:D}";
        Assert.Equal(taskPath, created.Headers.Location!.AbsolutePath);
        Assert.Equal(request, await admin.GetFromJsonAsync<WorkspaceRestoreView>(url));
        using (var replay = await Post(owner, url, ownerCsrf, input, key))
            Assert.Equal(request, await replay.Content.ReadFromJsonAsync<WorkspaceRestoreView>());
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
        var view = (await owner.GetFromJsonAsync<WorkspaceRestoreView>(taskPath))!;
        var control = new WorkspaceRestoreControl("recover", view.Version, view.RequestSha256, true);
        var endpoint = taskPath + "/control";
        using (var invalid = await Post(owner, endpoint, ownerCsrf, control with { Action = "release" }))
            Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        using (var wrong = await Post(owner, endpoint, ownerCsrf, control with { RequestSha256 = new string('c', 64) }))
            Assert.Equal(HttpStatusCode.Conflict, wrong.StatusCode);
        using (var denied = await Post(outsider, endpoint, await Csrf(outsider), control))
            Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        using (var recover = await Post(admin, endpoint, adminCsrf, control))
            Assert.Equal(HttpStatusCode.Accepted, recover.StatusCode);
        using (var stale = await Post(owner, endpoint, ownerCsrf, control))
            Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);

        async Task Settle(WorkspaceRestoreAction action)
        {
            var lease = Assert.IsType<WorkspaceRestoreLease>(await a.ClaimAsync(default));
            Assert.Equal(action, lease.Claim.Action);
            Assert.True(await a.RecordAsync(lease, receipt with { Action = action }, default));
        }
        await Settle(WorkspaceRestoreAction.Recover);
        Assert.Null(await b.ClaimAsync(default));
        view = (await admin.GetFromJsonAsync<WorkspaceRestoreView>(taskPath))!;
        Assert.Equal("Succeeded", view.Phase);
        using (var cleanup = await Post(owner, endpoint, ownerCsrf, control with { Action = "cleanup", ExpectedVersion = view.Version }))
            Assert.Equal(HttpStatusCode.Accepted, cleanup.StatusCode);
        await Settle(WorkspaceRestoreAction.Cleanup);
        await Settle(WorkspaceRestoreAction.Release);
        Assert.Equal("Released", (await owner.GetFromJsonAsync<WorkspaceRestoreView>(taskPath))!.Phase);
        await new WorkspaceLifecycleRepository(second, clock).RequireIdleAsync(original.Workspace.Id, default);
        // Remove only the synthetic intent before the archive fixture changes epoch.
        Assert.Equal(1, await second.WorkspaceRestoreIntents.Where(row => row.Id == request.TaskId &&
            row.WorkspaceId == original.Workspace.Id && row.Phase == "Released").ExecuteDeleteAsync());
    }
}
