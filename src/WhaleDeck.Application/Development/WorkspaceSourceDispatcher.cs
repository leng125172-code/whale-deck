namespace WhaleDeck.Application.Development;

public sealed class WorkspaceSourceDispatcher(IWorkspaceSourceStore store, WorkspaceSources access, IWorkspaceSourceGateway gateway)
{
    public async Task TickAsync(CancellationToken token)
    {
        var claim = await store.ClaimAsync(token);
        if (claim is null) return;
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token);
        lifetime.CancelAfter(TimeSpan.FromSeconds(claim.Import.PreviousImportId is not null &&
            claim.Import.State == WorkspaceSources.Publishing ? 145 : 118));
        var work = lifetime.Token;
        try
        {
            switch (claim.Import.State)
            {
                case WorkspaceSources.Acquiring:
                    await AcquireAsync(claim, work);
                    break;
                case WorkspaceSources.Ready:
                    await StageAsync(claim, work);
                    break;
                case WorkspaceSources.Publishing:
                    await PublishAsync(claim, work);
                    break;
                case WorkspaceSources.Canceling:
                    await CancelAsync(claim, work);
                    break;
                default:
                    throw new InvalidDataException("WORKSPACE_SOURCE_CLAIM_INVALID");
            }
        }
        catch (UnauthorizedAccessException) when (claim.Import.State == WorkspaceSources.Acquiring)
        {
            await store.AdvanceAsync(claim, WorkspaceSources.Canceling, null, WorkspaceSources.AuthorizationEndedCode, token);
        }
        catch (WorkspaceSourceException error) when (claim.Import.State == WorkspaceSources.Acquiring &&
            error.Failure is WorkspaceSourceFailure.Rejected or WorkspaceSourceFailure.Conflict or WorkspaceSourceFailure.Integrity)
        {
            var code = error.Failure switch
            {
                WorkspaceSourceFailure.Conflict => "WORKSPACE_SOURCE_GIT_SNAPSHOT_CHANGED",
                WorkspaceSourceFailure.Integrity => "WORKSPACE_SOURCE_GIT_INTEGRITY",
                _ => "WORKSPACE_SOURCE_GIT_REJECTED"
            };
            await store.AdvanceAsync(claim, WorkspaceSources.Failed, null, code, token);
        }
        catch (WorkspaceSourceException error) when (claim.Import.State == WorkspaceSources.Publishing &&
            claim.Merge is not null && error.HostCode == "WORKSPACE_SOURCE_CAPACITY")
        {
            await store.DeferAsync(claim, error.HostCode, token);
        }
        catch (WorkspaceSourceException error) when (claim.Import.State != WorkspaceSources.Canceling &&
            error.Failure is WorkspaceSourceFailure.Rejected or WorkspaceSourceFailure.Conflict)
        {
            var code = error.Failure != WorkspaceSourceFailure.Conflict ? "WORKSPACE_SOURCE_ARCHIVE_REJECTED" :
                error.HostCode is "WORKSPACE_SOURCE_WORK_BASE_CONFLICT" or "WORKSPACE_SOURCE_WORK_CHANGED" or
                    "WORKSPACE_SOURCE_WORK_DIRTY" or "WORKSPACE_SOURCE_MERGE_CHANGED"
                    ? error.HostCode : "WORKSPACE_SOURCE_HOST_CONFLICT";
            await store.AdvanceAsync(claim, WorkspaceSources.Canceling, null, code, token);
        }
        catch (WorkspaceSourceException error)
        {
            await store.DeferAsync(claim, error.Message, token);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            await store.DeferAsync(claim, "WORKSPACE_SOURCE_TIMEOUT", token);
        }
    }

    private async Task AcquireAsync(WorkspaceSourceClaim claim, CancellationToken token)
    {
        if (!await AuthorizedAsync(claim, token))
        {
            await store.AdvanceAsync(claim, WorkspaceSources.Canceling, null, WorkspaceSources.AuthorizationEndedCode, token);
            return;
        }
        using var acquisition = CancellationTokenSource.CreateLinkedTokenSource(token);
        using var database = new SemaphoreSlim(1);
        var watch = WatchAsync();
        try
        {
            await gateway.AcquireGitAsync(claim,
                (proof, lifetime) => WithDatabaseAsync(async () =>
                {
                    if (!await AuthorizedAsync(claim, lifetime))
                        throw new UnauthorizedAccessException(WorkspaceSources.AuthorizationEndedCode);
                    await store.BindGitAsync(claim, proof, lifetime);
                }, lifetime),
                (offset, bytes, lifetime) => WithDatabaseAsync(() => store.AppendGitAsync(claim, offset, bytes, lifetime), lifetime),
                acquisition.Token);
        }
        finally
        {
            await acquisition.CancelAsync();
            try { await watch; }
            catch (OperationCanceledException) when (acquisition.IsCancellationRequested) { }
        }
        if (await AuthorizedAsync(claim, token)) await store.CompleteGitAsync(claim, token);
        else await store.AdvanceAsync(claim, WorkspaceSources.Canceling, null, WorkspaceSources.AuthorizationEndedCode, token);

        async Task WatchAsync()
        {
            using var poll = new PeriodicTimer(TimeSpan.FromSeconds(2));
            try
            {
                while (await poll.WaitForNextTickAsync(acquisition.Token))
                    await WithDatabaseAsync(async () =>
                    {
                        if (!await store.IsCurrentAsync(claim, acquisition.Token)) await acquisition.CancelAsync();
                    }, acquisition.Token);
            }
            finally { await acquisition.CancelAsync(); }
        }

        // The lease check shares the scoped DbContext with archive writes.
        async Task WithDatabaseAsync(Func<Task> action, CancellationToken lifetime)
        {
            await database.WaitAsync(lifetime);
            try { await action(); }
            finally { database.Release(); }
        }
    }

    private async Task StageAsync(WorkspaceSourceClaim claim, CancellationToken token)
    {
        if (!await AuthorizedAsync(claim, token))
        {
            await store.AdvanceAsync(claim, WorkspaceSources.Canceling, null, WorkspaceSources.AuthorizationEndedCode, token);
            return;
        }
        var observed = await InspectAsync(claim, token);
        if (observed is null)
        {
            if (!await AuthorizedAsync(claim, token))
            {
                await store.AdvanceAsync(claim, WorkspaceSources.Canceling, null, WorkspaceSources.AuthorizationEndedCode, token);
                return;
            }
            if (!await store.IsCurrentAsync(claim, token)) { await store.DeferAsync(claim, null, token); return; }
            observed = await gateway.StageSourceAsync(claim, store.ReadChunksAsync(claim, token), token);
        }
        if (observed.State != WorkspaceSources.Staged) throw Integrity();
        if (observed.Plan.Update?.PreviousContentSha256 != claim.BaseContentSha256) throw Integrity();
        if (claim.Import.Git?.Snapshot is { } git &&
            (observed.Plan.FileCount != git.FileCount || observed.Plan.TotalBytes != git.TotalBytes)) throw Integrity();
        await store.AdvanceAsync(claim, WorkspaceSources.Staged, observed.Plan, null, token);
    }

    private async Task PublishAsync(WorkspaceSourceClaim claim, CancellationToken token)
    {
        var expected = claim.Import.Plan ?? throw Integrity();
        var observed = await InspectAsync(claim, token) ?? throw Integrity();
        var mergeSha = claim.Merge?.MergeSha256;
        if (observed.Plan != expected || claim.Import.MergeSha256 != mergeSha ||
            (observed.State == WorkspaceSources.Staged && observed.MergeSha256 is null ? false : observed.MergeSha256 != mergeSha))
            throw Integrity();
        if (observed.State == WorkspaceSources.Published)
        {
            await store.AdvanceAsync(claim, WorkspaceSources.Published, expected, null, token);
            return;
        }
        if (observed.State is not (WorkspaceSources.Staged or "PublishUnconfirmed")) throw Integrity();
        if (claim.Import.Code == WorkspaceSources.AuthorizationEndedCode || !await AuthorizedAsync(claim, token))
        {
            if (observed.State == WorkspaceSources.Staged)
            {
                await store.AdvanceAsync(claim, WorkspaceSources.Canceling, expected, WorkspaceSources.AuthorizationEndedCode, token);
                return;
            }
            if (claim.Merge is null) throw Integrity();
            // Only complete bookkeeping for the already-applied swap. The host
            // independently fences this recovery against doing any new exchange.
            claim = claim with { RecoverMergeOnly = true };
        }
        if (!await store.IsCurrentAsync(claim, token)) { await store.DeferAsync(claim, null, token); return; }
        var result = claim.Merge is not null && !claim.RecoverMergeOnly
            ? await PublishAuthorizedMergeAsync(claim, expected, token)
            : await gateway.PublishSourceAsync(claim, expected, token);
        if (result is null) return;
        if (result.State != WorkspaceSources.Published || result.Plan != expected || result.MergeSha256 != mergeSha) throw Integrity();
        await store.AdvanceAsync(claim, WorkspaceSources.Published, expected, null, token);
    }

    private async Task<WorkspaceSourceObservation?> PublishAuthorizedMergeAsync(WorkspaceSourceClaim claim, WorkspaceSourcePlan expected,
        CancellationToken token)
    {
        using var publication = CancellationTokenSource.CreateLinkedTokenSource(token);
        string? interruption = null;
        var watch = WatchAsync();
        try
        {
            return await gateway.PublishSourceAsync(claim, expected, publication.Token);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested && publication.IsCancellationRequested)
        {
            // The host may already have exchanged the trees. Defer to inspection
            // before deciding whether to discard or complete the admitted action.
        }
        finally
        {
            await publication.CancelAsync();
            try { await watch; }
            catch (OperationCanceledException) when (publication.IsCancellationRequested) { }
        }
        await store.DeferAsync(claim, interruption, token);
        return null;

        async Task WatchAsync()
        {
            using var poll = new PeriodicTimer(TimeSpan.FromSeconds(2));
            try
            {
                while (await poll.WaitForNextTickAsync(publication.Token))
                {
                    // This is the only consumer of the scoped DbContext until the
                    // host call and the watch have both finished.
                    if (!await store.IsCurrentAsync(claim, publication.Token)) return;
                    if (await AuthorizedAsync(claim, publication.Token)) continue;
                    interruption = WorkspaceSources.AuthorizationEndedCode;
                    return;
                }
            }
            finally { await publication.CancelAsync(); }
        }
    }

    private async Task CancelAsync(WorkspaceSourceClaim claim, CancellationToken token)
    {
        var observed = await InspectAsync(claim, token);
        var expected = claim.Import.Plan;
        if (observed is null)
        {
            if (expected is not null) throw Integrity();
            await gateway.AbortSourceAsync(claim, token);
        }
        else
        {
            if (expected is not null && observed.Plan != expected) throw Integrity();
            if (observed.State is WorkspaceSources.Staged or "DiscardUnconfirmed")
                observed = await gateway.DiscardSourceAsync(claim, observed.Plan, token);
            if (observed.State != "Discarded") throw Integrity();
        }
        var failed = claim.Import.Code is "WORKSPACE_SOURCE_HOST_CONFLICT" or "WORKSPACE_SOURCE_ARCHIVE_REJECTED" or
            "WORKSPACE_SOURCE_WORK_BASE_CONFLICT" or "WORKSPACE_SOURCE_WORK_CHANGED" or "WORKSPACE_SOURCE_WORK_DIRTY" or
            "WORKSPACE_SOURCE_MERGE_CHANGED";
        await store.AdvanceAsync(claim, failed ? WorkspaceSources.Failed : WorkspaceSources.Canceled, expected, claim.Import.Code, token);
    }

    private async Task<WorkspaceSourceObservation?> InspectAsync(WorkspaceSourceClaim claim, CancellationToken token)
    {
        try { return await gateway.InspectSourceAsync(claim, token); }
        catch (WorkspaceSourceException error) when (error.Failure == WorkspaceSourceFailure.Missing) { return null; }
    }

    private async Task<bool> AuthorizedAsync(WorkspaceSourceClaim claim, CancellationToken token)
    {
        try
        {
            var live = await access.RequireAsync(claim.Actor, claim.Workspace.Id, claim.Import.ImportId, token);
            return live.LifecycleState == "Active" && live.LifecycleVersion == claim.Workspace.LifecycleVersion &&
                (claim.Import.Git is null || access.RequireGitGrant(claim.Actor, claim.Import.Git.RepositoryId).CredentialRef == claim.GitCredentialRef) &&
                live.Version == claim.Workspace.Version && live.StorageRootId == claim.Workspace.StorageRootId &&
                live.EnvironmentSha256 == claim.Workspace.EnvironmentSha256 && live.Budget == claim.Workspace.Budget;
        }
        catch (Exception error) when (error is UnauthorizedAccessException or KeyNotFoundException ||
            error is InvalidOperationException { Message: "WORKSPACE_SOURCE_STORAGE_REQUIRED" }) { return false; }
    }

    private static WorkspaceSourceException Integrity() => new(WorkspaceSourceFailure.Integrity);
}
