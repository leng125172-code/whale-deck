using System.Data;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using WhaleDeck.Application.Models;
using WhaleDeck.Application.Services;

namespace WhaleDeck.Infrastructure.Persistence;

public sealed class AiProviderRepository(PlatformDbContext db, IAiCredentialProtector protector) : IAiProviderRepository
{
    public Task<AiProviderRegistry> ReadAsync(string owner, CancellationToken token) =>
        db.Database.CreateExecutionStrategy().ExecuteAsync<AiProviderRegistry>(async _ =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, token);
            var result = await ViewAsync(owner, token); await transaction.CommitAsync(token); return result;
        }, token);

    public Task<AiProviderRegistry> SaveAsync(TerminalActor actor, SaveAiProviderRegistry command, DateTimeOffset now,
        Func<CancellationToken, Task> authorize, CancellationToken token)
    {
        var frozen = AiProviderRules.Freeze(command); AiProviderRules.Validate(frozen, token);
        return WriteAsync(actor, frozen.ExpectedVersion, "ai.provider.save", now, async () =>
        {
            var current = await LoadAsync(actor.Subject, token);
            var incoming = frozen.Providers.Select(item => item.Id).Concat(frozen.Connections.Select(item => item.Id)).Concat(frozen.Models.Select(item => item.Id)).ToHashSet();
            var removed = current.Providers.Select(item => item.Id).Concat(current.Connections.Select(item => item.Id)).Concat(current.Models.Select(item => item.Id))
                .Where(id => !incoming.Contains(id)).ToHashSet();
            var removedPurposes = current.Purposes.Select(item => item.Purpose).Except(frozen.Purposes.Select(item => item.Purpose), StringComparer.Ordinal).ToHashSet(StringComparer.Ordinal);
            if (!removed.SetEquals(frozen.ConfirmedRemovedIds) || !removedPurposes.SetEquals(frozen.ConfirmedRemovedPurposes))
                throw new InvalidOperationException("AI_PROVIDER_REMOVAL_CONFIRMATION_REQUIRED");
            foreach (var item in frozen.Connections)
            {
                var old = current.Connections.SingleOrDefault(row => row.Id == item.Id);
                if (old is not null && current.Credentials.Any(row => row.ConnectionId == item.Id) &&
                    AiProviderRegistryService.Binding(actor.Subject, Connection(old)) != AiProviderRegistryService.Binding(actor.Subject, item))
                    throw new InvalidOperationException("AI_PROVIDER_CREDENTIAL_REBIND_REQUIRED");
            }
            // Restrict FKs retain references; only explicitly confirmed missing children are deleted.
            db.AiPurposes.RemoveRange(current.Purposes.Where(row => removedPurposes.Contains(row.Purpose)));
            db.AiModels.RemoveRange(current.Models.Where(row => removed.Contains(row.Id)));
            db.AiConnections.RemoveRange(current.Connections.Where(row => removed.Contains(row.Id)));
            db.AiProviders.RemoveRange(current.Providers.Where(row => removed.Contains(row.Id)));
            foreach (var item in frozen.Providers)
            {
                var json = JsonSerializer.Serialize(item); var old = current.Providers.SingleOrDefault(row => row.Id == item.Id);
                if (old is null) db.AiProviders.Add(new() { OwnerSubject = actor.Subject, Id = item.Id, Version = 1, DefinitionJson = json });
                else if (!Same(old.DefinitionJson, json)) { old.DefinitionJson = json; old.Version = Next(old.Version); }
            }
            foreach (var item in frozen.Connections)
            {
                var json = JsonSerializer.Serialize(item); var old = current.Connections.SingleOrDefault(row => row.Id == item.Id);
                if (old is null) db.AiConnections.Add(new() { OwnerSubject = actor.Subject, Id = item.Id, ProviderId = item.ProviderId, Version = 1, DefinitionJson = json });
                else if (old.ProviderId != item.ProviderId || !Same(old.DefinitionJson, json))
                { old.ProviderId = item.ProviderId; old.DefinitionJson = json; old.Version = Next(old.Version); }
            }
            foreach (var item in frozen.Models)
            {
                var json = JsonSerializer.Serialize(item); var old = current.Models.SingleOrDefault(row => row.Id == item.Id);
                if (old is null) db.AiModels.Add(new() { OwnerSubject = actor.Subject, Id = item.Id, ConnectionId = item.ConnectionId, Version = 1, DefinitionJson = json });
                else if (old.ConnectionId != item.ConnectionId || !Same(old.DefinitionJson, json))
                { old.ConnectionId = item.ConnectionId; old.DefinitionJson = json; old.Version = Next(old.Version); }
            }
            foreach (var item in frozen.Purposes)
            {
                var json = JsonSerializer.Serialize(item); var old = current.Purposes.SingleOrDefault(row => row.Purpose == item.Purpose);
                if (old is null) db.AiPurposes.Add(new() { OwnerSubject = actor.Subject, Purpose = item.Purpose, ModelId = item.ModelId, Version = 1, DefinitionJson = json });
                else if (old.ModelId != item.ModelId || !Same(old.DefinitionJson, json))
                { old.ModelId = item.ModelId; old.DefinitionJson = json; old.Version = Next(old.Version); }
            }
            await db.SaveChangesAsync(token);
        }, authorize, token);
    }

    public Task<AiProviderRegistry> ChangeCredentialAsync(TerminalActor actor, Guid connectionId, long version, byte[]? protectedValue,
        DateTimeOffset now, Func<CancellationToken, Task> authorize, CancellationToken token)
    {
        if (protectedValue is { Length: 0 or > 65536 }) throw AiProviderRules.Invalid();
        var frozen = protectedValue?.ToArray();
        return WriteAsync(actor, version, frozen is null ? "ai.provider.credential.clear" : "ai.provider.credential.replace", now, async () =>
        {
            var connection = await db.AiConnections.SingleOrDefaultAsync(row => row.OwnerSubject == actor.Subject && row.Id == connectionId, token)
                ?? throw new KeyNotFoundException("AI_PROVIDER_NOT_FOUND");
            var secret = await db.AiCredentials.SingleOrDefaultAsync(row => row.OwnerSubject == actor.Subject && row.ConnectionId == connectionId, token);
            if (frozen is null) { if (secret is not null) db.AiCredentials.Remove(secret); }
            else
            {
                if (protector.State(AiProviderRegistryService.Binding(actor.Subject, Connection(connection)), frozen) != "configured")
                    throw new InvalidOperationException("AI_PROVIDER_CREDENTIAL_UNAVAILABLE");
                if (secret is null) db.AiCredentials.Add(new() { OwnerSubject = actor.Subject, ConnectionId = connectionId, ProtectedValue = frozen });
                else secret.ProtectedValue = frozen;
            }
            connection.Version = Next(connection.Version); await db.SaveChangesAsync(token);
        }, authorize, token);
    }

    private Task<AiProviderRegistry> WriteAsync(TerminalActor actor, long version, string action, DateTimeOffset now,
        Func<Task> operation, Func<CancellationToken, Task> authorize, CancellationToken token) =>
        db.Database.CreateExecutionStrategy().ExecuteAsync<AiProviderRegistry>(async _ =>
        {
            if (version is < 0 or long.MaxValue) throw AiProviderRules.Invalid();
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(token);
            try
            {
                var root = await db.AiRegistries.SingleOrDefaultAsync(row => row.OwnerSubject == actor.Subject, token);
                if ((root?.Version ?? 0) != version) throw AiProviderRules.Changed();
                if (root is null) { root = new() { OwnerSubject = actor.Subject }; db.AiRegistries.Add(root); }
                root.Version = Next(version);
                db.AuditEvents.Add(new() { ActorSubject = actor.Subject, Action = action, TargetType = "ai-provider-registry", TargetId = "settings",
                    TraceId = actor.TraceId, SourceIp = actor.SourceIp, OccurredAtUtc = now });
                // Win the root CAS before changing children or ciphertext. Losing writers roll back the audit too.
                await db.SaveChangesAsync(token); await operation();
                var result = await ViewAsync(actor.Subject, token);
                await authorize(token); token.ThrowIfCancellationRequested();
                await transaction.CommitAsync(token); return result;
            }
            catch (DbUpdateConcurrencyException) { throw AiProviderRules.Changed(); }
            catch (DbUpdateException error) when (error.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
            { throw AiProviderRules.Changed(); }
            catch (DbUpdateException error) when (error.InnerException is PostgresException { SqlState: PostgresErrorCodes.ForeignKeyViolation })
            { throw new InvalidOperationException("AI_PROVIDER_IN_USE"); }
        }, token);

    private async Task<AiProviderRegistry> ViewAsync(string owner, CancellationToken token)
    {
        var version = await db.AiRegistries.AsNoTracking().Where(row => row.OwnerSubject == owner).Select(row => row.Version).SingleOrDefaultAsync(token);
        var rows = await LoadAsync(owner, token);
        var providers = rows.Providers.Select(row => new AiProviderEntry(Decode<AiProviderDraft>(row.DefinitionJson) with { Id = row.Id }, row.Version)).ToArray();
        var connections = rows.Connections.Select(row =>
        {
            var definition = Connection(row); var binding = AiProviderRegistryService.Binding(owner, definition);
            return new AiConnectionEntry(definition, row.Version, protector.State(binding, rows.Credentials.SingleOrDefault(item => item.ConnectionId == row.Id)?.ProtectedValue));
        }).ToArray();
        var models = rows.Models.Select(row => new AiModelEntry(Decode<AiModelDraft>(row.DefinitionJson) with { Id = row.Id, ConnectionId = row.ConnectionId }, row.Version, "manual", "unknown")).ToArray();
        var purposes = rows.Purposes.Select(row => new AiPurposeEntry(Decode<AiPurposeDraft>(row.DefinitionJson) with { Purpose = row.Purpose, ModelId = row.ModelId }, row.Version)).ToArray();
        AiProviderRules.Validate(AiProviderRules.Freeze(new SaveAiProviderRegistry(version, providers.Select(item => item.Definition).ToArray(), connections.Select(item => item.Definition).ToArray(),
            models.Select(item => item.Definition).ToArray(), purposes.Select(item => item.Definition).ToArray(), [], [])), token);
        return new(version, providers.OrderBy(item => item.Definition.Order).ThenBy(item => item.Definition.Id).ToArray(), connections, models, purposes);
    }
    private async Task<Rows> LoadAsync(string owner, CancellationToken token)
    {
        var providers = await db.AiProviders.Where(row => row.OwnerSubject == owner).OrderBy(row => row.Id).Take(17).ToArrayAsync(token);
        var connections = await db.AiConnections.Where(row => row.OwnerSubject == owner).OrderBy(row => row.Id).Take(33).ToArrayAsync(token);
        var models = await db.AiModels.Where(row => row.OwnerSubject == owner).OrderBy(row => row.Id).Take(257).ToArrayAsync(token);
        var purposes = await db.AiPurposes.Where(row => row.OwnerSubject == owner).OrderBy(row => row.Purpose).Take(12).ToArrayAsync(token);
        var credentials = await db.AiCredentials.Where(row => row.OwnerSubject == owner).Take(33).ToArrayAsync(token);
        if (providers.Length > 16 || connections.Length > 32 || models.Length > 256 || purposes.Length > 11 || credentials.Length > 32) throw AiProviderRules.Limit();
        return new(providers, connections, models, purposes, credentials);
    }
    private static AiConnectionDraft Connection(AiConnectionRecord row) => Decode<AiConnectionDraft>(row.DefinitionJson) with { Id = row.Id, ProviderId = row.ProviderId };
    private static T Decode<T>(string json)
    {
        try { return JsonSerializer.Deserialize<T>(json) ?? throw AiProviderRules.Invalid(); }
        catch (JsonException) { throw AiProviderRules.Invalid(); }
    }
    private static bool Same(string a, string b)
    { using var first = JsonDocument.Parse(a); using var second = JsonDocument.Parse(b); return JsonElement.DeepEquals(first.RootElement, second.RootElement); }
    private static long Next(long version) => version is < 0 or long.MaxValue ? throw AiProviderRules.Changed() : version + 1;
    private sealed record Rows(AiProviderRecord[] Providers, AiConnectionRecord[] Connections, AiModelRecord[] Models, AiPurposeRecord[] Purposes, AiCredentialRecord[] Credentials);
}
