using Microsoft.EntityFrameworkCore;
using WhaleDeck.Application.Development;
using WhaleDeck.Application.Models;
using WhaleDeck.Domain.Entities;

namespace WhaleDeck.Infrastructure.Persistence;

public sealed class DevelopmentWorkspaceRegistry(PlatformDbContext db) : IDevelopmentWorkspaceRegistry
{
    public async Task<WorkspaceRegistrationReceipt?> FindReplayAsync(string subject, Guid key, string requestHash, CancellationToken token)
    {
        var row = await db.DevelopmentWorkspaces.AsNoTracking().SingleOrDefaultAsync(
            row => row.OwnerSubject == subject && row.RegistrationKey == key, token);
        if (row is null) return null;
        if (row.RequestSha256 != requestHash) throw new InvalidOperationException("WORKSPACE_REGISTRATION_KEY_CONFLICT");
        return new(Map(row), true);
    }

    public Task<WorkspaceRegistrationReceipt> RegisterAsync(TerminalActor actor, Guid key, string requestHash,
        WorkspaceDefinition workspace, WorkspaceBudget capacity, CancellationToken token) =>
        db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(token);
            await db.Database.ExecuteSqlRawAsync("SET LOCAL lock_timeout='3s'; SELECT pg_advisory_xact_lock(41307420);", token);
            var prior = await FindReplayAsync(actor.Subject, key, requestHash, token);
            if (prior is not null) return prior;

            if (await db.DevelopmentWorkspaces.AnyAsync(row => row.Slug == workspace.Slug, token))
                throw new InvalidOperationException("WORKSPACE_SLUG_CONFLICT");
            var totals = await db.DevelopmentWorkspaces.Where(row => !db.WorkspaceRetirementCompletions.Any(done => done.WorkspaceId == row.Id)).GroupBy(_ => 1).Select(rows => new
            {
                Cpu = rows.Sum(row => (long)row.CpuMillis), Memory = rows.Sum(row => (long)row.MemoryMiB),
                Disk = rows.Sum(row => (long)row.DiskMiB)
            }).SingleOrDefaultAsync(token);
            if ((totals?.Cpu ?? 0) + workspace.Budget.CpuMillis > capacity.CpuMillis ||
                (totals?.Memory ?? 0) + workspace.Budget.MemoryMiB > capacity.MemoryMiB ||
                (totals?.Disk ?? 0) + workspace.Budget.DiskMiB > capacity.DiskMiB)
                throw new InvalidOperationException("WORKSPACE_REGISTRATION_CAPACITY");

            db.DevelopmentWorkspaces.Add(new()
            {
                Id = workspace.Id, Slug = workspace.Slug, OwnerSubject = actor.Subject, StorageRootId = workspace.StorageRootId,
                State = workspace.State, Version = workspace.Version, CpuMillis = workspace.Budget.CpuMillis,
                MemoryMiB = workspace.Budget.MemoryMiB, DiskMiB = workspace.Budget.DiskMiB,
                EnvironmentJson = DevelopmentWorkspaces.EncodeEnvironment(workspace.Environment), EnvironmentSha256 = workspace.EnvironmentSha256,
                TemplateKey = workspace.Template?.Key, TemplateSha256 = workspace.Template?.ManifestSha256,
                RegistrationKey = key, RequestSha256 = requestHash, CreatedAtUtc = workspace.CreatedAtUtc
            });
            db.AuditEvents.Add(new()
            {
                ActorSubject = actor.Subject, Action = "development.workspace.register", TargetType = "workspace",
                TargetId = workspace.Id.ToString("D"), TraceId = actor.TraceId, SourceIp = actor.SourceIp, OccurredAtUtc = workspace.CreatedAtUtc
            });
            await db.SaveChangesAsync(token);
            await transaction.CommitAsync(token);
            return new WorkspaceRegistrationReceipt(workspace, false);
        });

    public async Task<WorkspaceDefinition?> FindAsync(Guid id, string? owner, CancellationToken token)
    {
        var row = await Scope(owner).SingleOrDefaultAsync(row => row.Id == id, token);
        return row is null ? null : Map(row);
    }

    public async Task<WorkspacePage> ListAsync(string? owner, string? after, int take, CancellationToken token)
    {
        var rows = await Scope(owner, after).OrderBy(row => row.Slug).Take(take + 1).ToArrayAsync(token);
        return new([.. rows.Take(take).Select(Map)], rows.Length > take ? rows[take - 1].Slug : null);
    }

    public Task<WorkspaceDefinition> BeginStorageAllocationAsync(TerminalActor actor, WorkspaceStoragePlan plan,
        DateTimeOffset now, CancellationToken token) =>
        TransitionStorageAsync(actor, plan, WorkspaceStorageAllocation.Allocating, now, token);

    public Task<WorkspaceDefinition> CompleteStorageAllocationAsync(TerminalActor actor, WorkspaceStoragePlan plan,
        DateTimeOffset now, CancellationToken token) =>
        TransitionStorageAsync(actor, plan, WorkspaceStorageAllocation.Allocated, now, token);

    private Task<WorkspaceDefinition> TransitionStorageAsync(TerminalActor actor, WorkspaceStoragePlan plan,
        string target, DateTimeOffset now, CancellationToken token) =>
        db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(token);
            await db.Database.ExecuteSqlRawAsync("SET LOCAL lock_timeout='3s'", token);
            var locked = await db.DevelopmentWorkspaces.FromSqlInterpolated($"""
                SELECT * FROM development_workspaces WHERE id = {plan.WorkspaceId}
                    AND owner_subject = {actor.Subject} FOR UPDATE
                """).ToListAsync(token);
            var row = locked.SingleOrDefault() ?? throw new KeyNotFoundException("WORKSPACE_NOT_FOUND");
            var workspace = Map(row);
            if (row.LifecycleState != "Active") throw new InvalidOperationException("WORKSPACE_LIFECYCLE_INACTIVE");
            if (WorkspaceStorageAllocation.BuildPlan(workspace) != plan ||
                (row.State != WorkspaceStorageAllocation.Registered && row.StoragePlanSha256 != plan.PlanSha256))
                throw new InvalidOperationException("WORKSPACE_STORAGE_PLAN_CHANGED");

            if (row.State == target || row.State == WorkspaceStorageAllocation.Allocated)
                return workspace;
            var beginning = target == WorkspaceStorageAllocation.Allocating;
            var expected = beginning ? WorkspaceStorageAllocation.Registered : WorkspaceStorageAllocation.Allocating;
            if (row.State != expected) throw new InvalidOperationException("WORKSPACE_STORAGE_STATE_CHANGED");

            var earliest = row.StorageAllocationStartedAtUtc ?? row.CreatedAtUtc;
            var at = now < earliest ? earliest : now;
            if (beginning)
            {
                row.StoragePlanSha256 = plan.PlanSha256;
                row.StorageAllocationStartedAtUtc = at;
            }
            else
            {
                row.StorageAllocatedAtUtc = at;
            }
            row.State = target;
            row.Version++;
            db.AuditEvents.Add(new()
            {
                ActorSubject = actor.Subject, Action = beginning ? "development.workspace.storage.begin" : "development.workspace.storage.complete",
                TargetType = "workspace", TargetId = row.Id.ToString("D"), TraceId = actor.TraceId, SourceIp = actor.SourceIp, OccurredAtUtc = at
            });
            await db.SaveChangesAsync(token);
            await transaction.CommitAsync(token);
            return Map(row);
        });

    private IQueryable<DevelopmentWorkspaceRecord> Scope(string? owner, string? after = null)
    {
        var query = (after is null ? db.DevelopmentWorkspaces :
            db.DevelopmentWorkspaces.FromSqlInterpolated($"SELECT * FROM development_workspaces WHERE slug > {after}")).AsNoTracking();
        return owner is null ? query : query.Where(row => row.OwnerSubject == owner);
    }

    internal static WorkspaceDefinition Map(DevelopmentWorkspaceRecord row) => new(
        row.Id, row.Slug, row.OwnerSubject, row.StorageRootId, row.State, row.Version,
        new(row.CpuMillis, row.MemoryMiB, row.DiskMiB), DevelopmentWorkspaces.DecodeEnvironment(row.EnvironmentJson, row.EnvironmentSha256),
        row.EnvironmentSha256, row.CreatedAtUtc)
        {
            LifecycleState = row.LifecycleState, LifecycleVersion = row.LifecycleVersion,
            Template = row.TemplateKey is { } key && row.TemplateSha256 is { } digest ? new(key, digest) : null
        };
}
