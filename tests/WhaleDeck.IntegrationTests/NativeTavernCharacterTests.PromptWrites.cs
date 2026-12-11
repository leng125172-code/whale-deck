using System.Text.Json;
using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using WhaleDeck.Application.Services;
using WhaleDeck.Infrastructure.Persistence;

namespace WhaleDeck.IntegrationTests;

public sealed partial class NativeTavernCharacterTests
{
    [NativeTavernPostgresFact]
    public Task PromptRevocationDuringInitialWriteRollsBackConfigurationAndAudit() => VerifyPromptRevocation(false);

    [NativeTavernPostgresFact]
    public Task PromptRevocationDuringUpdateRollsBackConfigurationAndAudit() => VerifyPromptRevocation(true);

    [NativeTavernPostgresFact]
    public async Task PromptArraysFreezeBeforeTheFirstAsynchronousDatabaseRead()
    {
        var token = CancellationToken.None;
        var triggers = new[] { "normal" };
        var module = new TavernPromptModule(Guid.NewGuid(), "Original", "CONTENT", "system", 0, true, triggers);
        var modules = new[] { module };
        var gate = new PromptQueryGate(() => { triggers[0] = "invalid-after-validation"; modules[0] = module with { Name = "Mutated" }; });
        var options = new DbContextOptionsBuilder<PlatformDbContext>().UseNpgsql(Connection()).Options;
        await using var db = new PlatformDbContext(new DbContextOptionsBuilder<PlatformDbContext>().UseNpgsql(Connection()).AddInterceptors(gate).Options);
        await db.Database.MigrateAsync(token);
        using var previews = new TavernCardImportPreviews(TimeProvider.System);
        var access = new TavernCharacters(new(UseGroup.ToString("D")), new Directory(), new Sessions(), new TavernCharacterRepository(db), TimeProvider.System, previews);
        var owner = Actor("prompt-freeze-" + Guid.NewGuid().ToString("N"));
        gate.Armed = true;
        var saved = await new TavernPrompts(access, new TavernPromptRepository(db), TimeProvider.System).SaveAsync(owner,
            new(0, new("MAIN", "", "", modules)), token);
        Assert.False(gate.Armed); Assert.Equal("Mutated", modules[0].Name); Assert.Equal("invalid-after-validation", triggers[0]);
        await using var reopened = new PlatformDbContext(options);
        var persisted = await new TavernPromptRepository(reopened).ReadAsync(owner.Subject, token);
        Assert.Equal("Original", Assert.Single(persisted.Draft.Modules!).Name);
        Assert.Equal("normal", Assert.Single(Assert.Single(saved.Draft.Modules!).Triggers!));
        Assert.Equal("normal", Assert.Single(Assert.Single(persisted.Draft.Modules!).Triggers!));
    }

    [NativeTavernPostgresFact]
    public async Task PromptCancellationAfterSqlWritesAndCompetingVersionsLeaveOneAtomicOutcome()
    {
        var token = CancellationToken.None;
        var options = new DbContextOptionsBuilder<PlatformDbContext>().UseNpgsql(Connection(), pg => pg.EnableRetryOnFailure(3)).Options;
        await using var db = new PlatformDbContext(options); await db.Database.MigrateAsync(token);
        var owner = Actor("prompt-cancel-" + Guid.NewGuid().ToString("N")); var repository = new TavernPromptRepository(db);
        var initial = new TavernPromptDraft("KEEP", "", "", []);
        await repository.SaveAsync(owner, new(0, initial), DateTimeOffset.UtcNow, _ => Task.CompletedTask, token);
        using var cancel = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => repository.SaveAsync(owner, new(1, initial with { Main = "CANCELLED" }),
            DateTimeOffset.UtcNow, _ => { cancel.Cancel(); return Task.CompletedTask; }, cancel.Token));
        await using var reopened = new PlatformDbContext(options);
        Assert.Equal(1, (await new TavernPromptRepository(reopened).ReadAsync(owner.Subject, token)).Version);
        Assert.Equal("KEEP", (await new TavernPromptRepository(reopened).ReadAsync(owner.Subject, token)).Draft.Main);
        Assert.Single(await reopened.AuditEvents.AsNoTracking().Where(row => row.ActorSubject == owner.Subject).ToArrayAsync(token));
        foreach (var existing in new[] { false, true })
        {
            var actor = Actor("prompt-race-" + Guid.NewGuid().ToString("N"));
            if (existing) await repository.SaveAsync(actor, new(0, initial), DateTimeOffset.UtcNow, _ => Task.CompletedTask, token);
            var version = existing ? 1 : 0;
            async Task<bool> Write(string text)
            {
                await using var connection = new PlatformDbContext(options);
                try
                {
                    await new TavernPromptRepository(connection).SaveAsync(actor, new(version, initial with { Main = text }),
                        DateTimeOffset.UtcNow, _ => Task.CompletedTask, token);
                    return true;
                }
                catch (InvalidOperationException error) when (error.Message == "TAVERN_PROMPT_CHANGED") { return false; }
            }
            Assert.Single(await Task.WhenAll(Write("FIRST"), Write("SECOND")), result => result);
            var after = await new TavernPromptRepository(reopened).ReadAsync(actor.Subject, token);
            Assert.Equal(version + 1, after.Version);
            Assert.True(after.Draft.Main is "FIRST" or "SECOND");
            var audits = await reopened.AuditEvents.AsNoTracking().Where(row => row.ActorSubject == actor.Subject).ToArrayAsync(token);
            Assert.Equal(version + 1, audits.Length); Assert.All(audits, row => Assert.Null(row.DetailJson));
        }
    }

    [NativeTavernPostgresFact]
    public async Task PromptReadsBoundStorageBeforeTransferAndCanRepairWithoutLoadingThePreviousBody()
    {
        var token = CancellationToken.None; var gate = new PromptQueryGate(() => { });
        var options = new DbContextOptionsBuilder<PlatformDbContext>().UseNpgsql(Connection()).AddInterceptors(gate).Options;
        await using var db = new PlatformDbContext(options); await db.Database.MigrateAsync(token);
        using var previews = new TavernCardImportPreviews(TimeProvider.System);
        var access = new TavernCharacters(new(UseGroup.ToString("D")), new Directory(), new Sessions(), new TavernCharacterRepository(db), TimeProvider.System, previews);
        var owner = Actor("prompt-budget-" + Guid.NewGuid().ToString("N")); var role = Guid.NewGuid();
        await access.SaveAsync(owner, role, new(0, new("Prompt budget role", "", "", "", "hello", [], "")), token);
        var chats = new TavernConversations(access, new TavernConversationRepository(db), TimeProvider.System);
        var chat = await chats.CreateAsync(owner, Guid.NewGuid(), new(role, "prompt budget"), token);
        var archive = await chats.ExportJsonlAsync(owner, chat.Id, chat.Version, token);
        var prompts = new TavernPrompts(access, new TavernPromptRepository(db), TimeProvider.System);
        var draft = new TavernPromptDraft("KEEP", "", "", []);
        await prompts.SaveAsync(owner, new(0, draft), token);
        var oversized = JsonSerializer.Serialize(draft with { Main = "PRIVATE_PROMPT_CANARY" + new string('x', TavernPrompts.MaximumStoredBytes) });
        await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE tavern_prompt_settings SET settings_json=CAST({oversized} AS jsonb) WHERE owner_subject={owner.Subject}", token);
        gate.Commands.Clear();
        var error = await Assert.ThrowsAsync<ArgumentException>(() => prompts.ReadAsync(owner, token));
        Assert.Equal("TAVERN_PROMPT_LIMIT", error.Message); Assert.Null(error.InnerException);
        Assert.Contains(gate.Commands, command => command.Contains("CASE WHEN", StringComparison.Ordinal));
        await Assert.ThrowsAsync<ArgumentException>(() => new TavernConversationRepository(db).ReadContextAsync(owner.Subject, chat.Id, chat.Version, token));
        gate.Commands.Clear();
        var repaired = await prompts.SaveAsync(owner, new(1, draft with { Main = "REPAIRED" }), token);
        Assert.Equal(2, repaired.Version);
        Assert.NotEmpty(gate.Commands); Assert.All(gate.Commands, command => Assert.DoesNotContain("settings_json", command, StringComparison.Ordinal));
        Assert.Equal("REPAIRED", (await prompts.ReadAsync(owner, token)).Draft.Main);
        var context = (await new TavernConversationRepository(db).ReadContextAsync(owner.Subject, chat.Id, chat.Version, token))!;
        Assert.Equal("REPAIRED", context.Prompts!.Draft.Main); Assert.Equal(2, context.Prompts.Version);
        foreach (var malformed in new[] { "null", "{\"Main\":123,\"Auxiliary\":\"\",\"PostHistory\":\"\",\"Modules\":[]}",
            "{\"Main\":\"PRIVATE_PROMPT_CANARY\",\"Auxiliary\":\"\",\"PostHistory\":\"\",\"Modules\":null}" })
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE tavern_prompt_settings SET settings_json=CAST({malformed} AS jsonb) WHERE owner_subject={owner.Subject}", token);
            var invalid = await Assert.ThrowsAsync<ArgumentException>(() => prompts.ReadAsync(owner, token));
            Assert.Equal("TAVERN_PROMPT_INVALID", invalid.Message); Assert.Null(invalid.InnerException);
        }
        await prompts.SaveAsync(owner, new(2, draft), token);
        await Assert.ThrowsAsync<ArgumentException>(() => prompts.SaveAsync(owner, new(long.MaxValue, draft), token));
        Assert.Equal(archive, await chats.ExportJsonlAsync(owner, chat.Id, chat.Version, token));
    }

    private static async Task VerifyPromptRevocation(bool existing)
    {
        var token = CancellationToken.None; var directory = new Directory();
        var owner = Actor("prompt-write-" + Guid.NewGuid().ToString("N"));
        var gate = new PromptSaveGate(() => directory.RevokedSubject = owner.Subject);
        var options = new DbContextOptionsBuilder<PlatformDbContext>().UseNpgsql(Connection()).Options;
        await using var db = new PlatformDbContext(new DbContextOptionsBuilder<PlatformDbContext>().UseNpgsql(Connection()).AddInterceptors(gate).Options);
        await db.Database.MigrateAsync(token);
        using var previews = new TavernCardImportPreviews(TimeProvider.System);
        var access = new TavernCharacters(new(UseGroup.ToString("D")), directory, new Sessions(), new TavernCharacterRepository(db), TimeProvider.System, previews);
        var prompts = new TavernPrompts(access, new TavernPromptRepository(db), TimeProvider.System);
        if (existing) await prompts.SaveAsync(owner, new(0, new("KEEP MAIN", "KEEP AUX", "KEEP POST", [])), token);
        var before = await prompts.ReadAsync(owner, token);
        var auditCount = await db.AuditEvents.AsNoTracking().CountAsync(row => row.ActorSubject == owner.Subject, token);
        gate.Armed = true;
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => prompts.SaveAsync(owner,
            new(before.Version, new("MUST NOT PERSIST", "", "", [])), token));
        await using var reopened = new PlatformDbContext(options);
        var after = await new TavernPromptRepository(reopened).ReadAsync(owner.Subject, token);
        var afterAudits = await reopened.AuditEvents.AsNoTracking().CountAsync(row => row.ActorSubject == owner.Subject, token);
        Assert.True(after.Version == before.Version && afterAudits == auditCount,
            $"Rejected prompt save persisted: expected version/audits {before.Version}/{auditCount}, actual {after.Version}/{afterAudits}.");
        Assert.Equal(JsonSerializer.Serialize(before.Draft), JsonSerializer.Serialize(after.Draft));
    }

    private sealed class PromptSaveGate(Action action) : SaveChangesInterceptor
    {
        internal bool Armed { get; set; }
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (Armed) { Armed = false; action(); }
            return ValueTask.FromResult(result);
        }
    }

    private sealed class PromptQueryGate(Action action) : DbCommandInterceptor
    {
        internal bool Armed { get; set; }
        internal List<string> Commands { get; } = [];
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.TrimStart().StartsWith("SELECT", StringComparison.OrdinalIgnoreCase) &&
                command.CommandText.Contains("tavern_prompt_settings", StringComparison.OrdinalIgnoreCase))
            {
                Commands.Add(command.CommandText);
                if (Armed) { Armed = false; action(); }
            }
            return ValueTask.FromResult(result);
        }
    }
}
