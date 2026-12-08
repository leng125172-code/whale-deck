using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using WhaleDeck.Application.Models;

namespace WhaleDeck.Application.Development;

public sealed record WorkspaceBudget(int CpuMillis, int MemoryMiB, int DiskMiB);
public sealed record WorkspaceRuntimePin(string Version, string Image);
public sealed record WorkspaceRuntimeSpec(string Key, string Version, string Image);
public sealed record WorkspaceEnvironment(int Version, WorkspaceRuntimeSpec[] Runtimes,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WorkspaceRuntimeSpec[]? Services = null);
public sealed record WorkspaceRegistrationCommand(string Slug, string StorageRootId, string[] Runtimes, WorkspaceBudget Budget)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WorkspaceTemplateReference? Template { get; init; }
}
public sealed record WorkspaceDefinition(Guid Id, string Slug, string OwnerSubject, string StorageRootId, string State,
    long Version, WorkspaceBudget Budget, WorkspaceEnvironment Environment, string EnvironmentSha256, DateTimeOffset CreatedAtUtc)
{
    public string LifecycleState { get; init; } = "Active";
    public long LifecycleVersion { get; init; } = 1;
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WorkspaceTemplateReference? Template { get; init; }
}
public sealed record WorkspaceRegistrationReceipt(WorkspaceDefinition Workspace, bool Replayed);
public sealed record WorkspaceCatalog(WorkspaceRuntimeSpec[] Runtimes, string[] StorageRootIds, WorkspaceBudget Capacity,
    WorkspaceTemplate[] Templates);
public sealed record WorkspaceTemplateReference(string Key, string ManifestSha256);
public sealed record WorkspaceTemplate(string Key, string ManifestSha256, WorkspaceRuntimeSpec[] Runtimes, WorkspaceBudget Budget,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WorkspaceRuntimeSpec[]? Services = null);
public sealed record WorkspaceTemplatePolicy(string[] Runtimes, WorkspaceBudget Budget, bool WithPostgres = false);
public sealed record WorkspacePage(WorkspaceDefinition[] Items, string? NextAfter);

public interface IWorkspaceStorageGateway
{
    Task AllocateAsync(TerminalActor actor, WorkspaceDefinition workspace, CancellationToken token);
    Task AttestAsync(TerminalActor actor, WorkspaceDefinition workspace, CancellationToken token);
}

public sealed class WorkspaceRegistrationPolicy
{
    public const int MaximumWorkspaceDiskMiB = 1024 * 1024;
    public string[] StorageRootIds { get; init; } = [];
    public Guid[] CreateGroupIds { get; init; } = [];
    public Dictionary<string, WorkspaceRuntimePin> Runtimes { get; init; } = new(StringComparer.Ordinal);
    public WorkspaceRuntimePin? Postgres { get; init; }
    public Dictionary<string, WorkspaceTemplatePolicy> Templates { get; init; } = new(StringComparer.Ordinal);
    public Dictionary<string, WorkspaceGitRepositoryGrant> GitRepositories { get; init; } = new(StringComparer.Ordinal);
    public WorkspaceBudget Capacity { get; init; } = new(8000, 16384, 102400);
    public int ReportRetentionDays { get; init; } = 14;
}

public interface IDevelopmentWorkspaceRegistry
{
    Task<WorkspaceRegistrationReceipt?> FindReplayAsync(string subject, Guid key, string requestHash, CancellationToken token);
    Task<WorkspaceRegistrationReceipt> RegisterAsync(TerminalActor actor, Guid key, string requestHash, WorkspaceDefinition workspace,
        WorkspaceBudget capacity, CancellationToken token);
    Task<WorkspaceDefinition?> FindAsync(Guid id, string? owner, CancellationToken token);
    Task<WorkspacePage> ListAsync(string? owner, string? after, int take, CancellationToken token);
    Task<WorkspaceDefinition> BeginStorageAllocationAsync(TerminalActor actor, WorkspaceStoragePlan plan,
        DateTimeOffset now, CancellationToken token);
    Task<WorkspaceDefinition> CompleteStorageAllocationAsync(TerminalActor actor, WorkspaceStoragePlan plan,
        DateTimeOffset now, CancellationToken token);
}

public sealed partial class DevelopmentWorkspaces(
    WorkspaceReportAuthorization authorization, IDevelopmentWorkspaceRegistry registry, WorkspaceRegistrationPolicy policy, TimeProvider clock)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly Dictionary<string, WorkspaceTemplatePolicy> BuiltInTemplates = new(StringComparer.Ordinal)
    {
        ["dotnet"] = new(["dotnet"], new(1000, 1024, 2048)),
        ["dotnet-vue"] = new(["dotnet", "node"], new(1000, 1024, 4096)),
        ["node-vue"] = new(["node"], new(500, 512, 1024)),
        ["python"] = new(["python"], new(500, 512, 1024))
    };

    public async Task<WorkspaceCatalog> CatalogAsync(TerminalActor actor, CancellationToken token)
    {
        await RequireCreatorAsync(actor, token);
        return new([.. policy.Runtimes.OrderBy(row => row.Key, StringComparer.Ordinal).Select(row => Spec(row.Key, row.Value))],
            policy.StorageRootIds.ToArray(), policy.Capacity,
            [.. BuiltInTemplates.Keys.Concat(policy.Templates.Keys).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)
                .Select(ResolveTemplate).OfType<WorkspaceTemplate>()]);
    }

    public async Task<WorkspaceRegistrationReceipt> RegisterAsync(
        TerminalActor actor, Guid key, WorkspaceRegistrationCommand command, CancellationToken token)
    {
        await RequireCreatorAsync(actor, token);
        if (key == Guid.Empty || !ValidKey(command.Slug) || !ValidKey(command.StorageRootId) ||
            !ValidRuntimes(command.Runtimes) || !ValidBudget(command.Budget) ||
            command.Template is { } selection && (!ValidKey(selection.Key) || !ValidDigest(selection.ManifestSha256)))
            throw new ArgumentException("WORKSPACE_REGISTRATION_INVALID");

        var canonical = command with { Runtimes = [.. command.Runtimes.Order(StringComparer.Ordinal)] };
        var requestHash = Digest(canonical);
        var previous = await registry.FindReplayAsync(actor.Subject, key, requestHash, token);
        if (previous is not null) return previous;
        var selected = command.Template is { } template ? ResolveTemplate(template.Key) : null;
        if (command.Template is { } reference &&
            (selected is null || selected.ManifestSha256 != reference.ManifestSha256 ||
             selected.Budget != canonical.Budget || !canonical.Runtimes.SequenceEqual(selected.Runtimes.Select(runtime => runtime.Key))))
            throw new InvalidOperationException("WORKSPACE_TEMPLATE_CHANGED");

        if (!policy.StorageRootIds.Contains(command.StorageRootId, StringComparer.Ordinal) ||
            canonical.Runtimes.Any(runtime => !policy.Runtimes.ContainsKey(runtime)) ||
            !WithinCapacity(command.Budget, policy.Capacity))
            throw new ArgumentException("WORKSPACE_REGISTRATION_NOT_APPROVED");

        var environment = new WorkspaceEnvironment(selected?.Services is null ? 1 : 2, selected?.Runtimes ??
            [.. canonical.Runtimes.Select(runtime => Spec(runtime, policy.Runtimes[runtime]))], selected?.Services);
        var now = clock.GetUtcNow();
        var createdAt = new DateTimeOffset(now.Ticks - now.Ticks % TimeSpan.TicksPerMicrosecond, TimeSpan.Zero);
        var workspace = new WorkspaceDefinition(Guid.NewGuid(), command.Slug, actor.Subject, command.StorageRootId,
            WorkspaceStorageAllocation.Registered, 1, command.Budget, environment, Digest(environment), createdAt)
        { Template = command.Template };
        return await registry.RegisterAsync(actor, key, requestHash, workspace, policy.Capacity, token);
    }

    public async Task<WorkspaceDefinition> GetAsync(TerminalActor actor, Guid id, CancellationToken token)
    {
        var current = await authorization.ResolveAsync(actor, token);
        return await registry.FindAsync(id, current.IsAdministrator ? null : actor.Subject, token)
            ?? throw new KeyNotFoundException("WORKSPACE_NOT_FOUND");
    }

    public async Task<WorkspacePage> ListAsync(TerminalActor actor, string? after, int take, CancellationToken token)
    {
        if (take is < 1 or > 100 || (after is not null && !ValidKey(after))) throw new ArgumentException("WORKSPACE_PAGE_INVALID");
        var current = await authorization.ResolveAsync(actor, token);
        return await registry.ListAsync(current.IsAdministrator ? null : actor.Subject, after, take, token);
    }

    public static void ValidatePolicy(WorkspaceRegistrationPolicy policy)
    {
        if (!policy.StorageRootIds.All(ValidKey) || policy.CreateGroupIds.Contains(Guid.Empty) || policy.ReportRetentionDays is < 1 or > 365 ||
            policy.Capacity is not { CpuMillis: >= 100, MemoryMiB: >= 128, DiskMiB: >= 256 } ||
            policy.Runtimes.Any(row => !ValidKey(row.Key) || row.Value is null || !VersionPattern().IsMatch(row.Value.Version ?? "") ||
                !ImagePattern().IsMatch(row.Value.Image ?? "")) ||
            policy.Postgres is { } postgres && !ValidPostgres(postgres.Version, postgres.Image) ||
            policy.Templates.Count > 32 ||
            policy.Templates.Any(row => !ValidKey(row.Key) || row.Value is null ||
                !ValidRuntimes(row.Value.Runtimes) || !ValidBudget(row.Value.Budget) ||
                !WithinCapacity(row.Value.Budget, policy.Capacity) ||
                row.Value.WithPostgres && (policy.Postgres is null || !HasPostgresBudget(row.Value.Budget)) ||
                row.Value.Runtimes.Any(runtime => !policy.Runtimes.ContainsKey(runtime))) ||
            policy.GitRepositories.Count > 128 ||
            policy.GitRepositories.Any(row => !ValidKey(row.Key) || row.Value is null ||
                row.Value.CredentialRef is { } reference && !ValidKey(reference) ||
                row.Value.Subjects is not { Length: >= 1 and <= 256 } ||
                row.Value.Subjects.Any(subject => string.IsNullOrWhiteSpace(subject) || subject.Length > 256 || subject.Any(char.IsControl))))
            throw new InvalidOperationException("WORKSPACE_REGISTRATION_POLICY_INVALID");
    }

    public static string EncodeEnvironment(WorkspaceEnvironment value) => JsonSerializer.Serialize(value, Json);
    public static WorkspaceEnvironment DecodeEnvironment(string value, string digest)
    {
        if (Hash(System.Text.Encoding.UTF8.GetBytes(value)) != digest)
            throw new InvalidDataException("WORKSPACE_ENVIRONMENT_INTEGRITY");
        var environment = JsonSerializer.Deserialize<WorkspaceEnvironment>(value, Json);
        if (environment is not { Version: 1, Services: null } &&
            (environment is not { Version: 2, Services: [{ Key: "postgres" } postgres] } ||
             !ValidPostgres(postgres.Version, postgres.Image)))
            throw new InvalidDataException("WORKSPACE_ENVIRONMENT_INTEGRITY");
        return environment;
    }

    internal async Task RequireCreatorAsync(TerminalActor actor, CancellationToken token)
    {
        var current = await authorization.ResolveAsync(actor, token);
        if (!current.IsAdministrator && !current.Groups.Any(group => Guid.TryParseExact(group, "D", out var id) &&
            policy.CreateGroupIds.Contains(id)))
            throw new UnauthorizedAccessException("WORKSPACE_CREATE_REQUIRED");
    }

    private static WorkspaceRuntimeSpec Spec(string key, WorkspaceRuntimePin pin) => new(key, pin.Version, pin.Image);
    private WorkspaceTemplate? ResolveTemplate(string key)
    {
        var template = policy.Templates.GetValueOrDefault(key) ?? BuiltInTemplates.GetValueOrDefault(key);
        if (template is null || !WithinCapacity(template.Budget, policy.Capacity) ||
            template.Runtimes.Any(runtime => !policy.Runtimes.ContainsKey(runtime)))
            return null;
        WorkspaceRuntimeSpec[] runtimes = [.. template.Runtimes.Order(StringComparer.Ordinal).Select(runtime => Spec(runtime, policy.Runtimes[runtime]))];
        WorkspaceRuntimeSpec[]? services = template.WithPostgres ? [Spec("postgres", policy.Postgres!)] : null;
        var digest = services is null ? Digest(new { key, runtimes, template.Budget }) :
            Digest(new { key, runtimes, template.Budget, services });
        return new(key, digest, runtimes, template.Budget, services);
    }

    private static bool ValidPostgres(string? version, string? image) =>
        version is not null && PostgresVersion().IsMatch(version) && image is not null && PostgresImage().IsMatch(image);

    private static bool HasPostgresBudget(WorkspaceBudget budget) =>
        budget is { CpuMillis: >= 500, MemoryMiB: >= 512 };

    private static bool ValidRuntimes(string[]? runtimes) => runtimes is { Length: > 0 and <= 4 } && runtimes.All(ValidKey) &&
        runtimes.Distinct(StringComparer.Ordinal).Count() == runtimes.Length;
    private static bool ValidBudget(WorkspaceBudget? budget) =>
        budget is { CpuMillis: >= 100, MemoryMiB: >= 128, DiskMiB: >= 256 and <= WorkspaceRegistrationPolicy.MaximumWorkspaceDiskMiB };
    private static bool WithinCapacity(WorkspaceBudget budget, WorkspaceBudget capacity) =>
        budget.CpuMillis <= capacity.CpuMillis && budget.MemoryMiB <= capacity.MemoryMiB && budget.DiskMiB <= capacity.DiskMiB;
    private static bool ValidDigest(string? value) => value is { Length: 64 } && value.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');
    private static bool ValidKey(string? value) => value is { Length: > 0 and <= 48 } && KeyPattern().IsMatch(value);
    private static string Digest<T>(T value) => Hash(JsonSerializer.SerializeToUtf8Bytes(value, Json));
    private static string Hash(byte[] value) => Convert.ToHexStringLower(SHA256.HashData(value));

    [GeneratedRegex("\\A[a-z0-9]+(?:-[a-z0-9]+)*\\z", RegexOptions.CultureInvariant)]
    private static partial Regex KeyPattern();
    [GeneratedRegex("\\A[0-9A-Za-z][0-9A-Za-z.+-]{0,47}\\z", RegexOptions.CultureInvariant)]
    private static partial Regex VersionPattern();
    [GeneratedRegex("\\A[a-z0-9][a-z0-9._/-]{2,199}@sha256:[a-f0-9]{64}\\z", RegexOptions.CultureInvariant)]
    private static partial Regex ImagePattern();
    [GeneratedRegex("\\A18\\.[0-9]{1,3}\\z", RegexOptions.CultureInvariant)]
    private static partial Regex PostgresVersion();
    [GeneratedRegex("\\A(?:docker\\.io/library/)?postgres@sha256:[a-f0-9]{64}\\z", RegexOptions.CultureInvariant)]
    private static partial Regex PostgresImage();

}
