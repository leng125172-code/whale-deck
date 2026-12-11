using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using WhaleDeck.Application.Services;
using WhaleDeck.Infrastructure;
using WhaleDeck.Infrastructure.Persistence;

namespace WhaleDeck.IntegrationTests;

public sealed partial class NativeTavernCharacterTests
{
    [NativeTavernPostgresFact]
    public async Task TemplatesPersistPrivateStablePresetsRejectInvalidSyntaxAndPreserveVersionedReferences()
    {
        var token = CancellationToken.None; var options = new DbContextOptionsBuilder<PlatformDbContext>().UseNpgsql(Connection()).Options;
        await using var db = new PlatformDbContext(options); await db.Database.MigrateAsync(token);
        using var previews = new TavernCardImportPreviews(TimeProvider.System);
        var directory = new Directory(); var sessions = new Sessions();
        var access = new TavernCharacters(new(UseGroup.ToString("D")), directory, sessions, new TavernCharacterRepository(db), TimeProvider.System, previews);
        var service = new TavernTemplateSettingsService(access, new TavernTemplateRepository(db), new TavernStorySyntaxParser(), TimeProvider.System);
        var owner = Actor("templates-" + Guid.NewGuid().ToString("N")); var peer = Actor("templates-peer-" + Guid.NewGuid().ToString("N"));
        var id = Guid.NewGuid(); var instructId = Guid.NewGuid();
        var draft = new TavernTemplateDraft
        {
            Context = new() { StoryString = "PRIVATE_TEMPLATE {{description}}", StoryStringRole = "assistant", StoryStringDepth = 5 },
            ContextPresets = [new(id, "私有 Context", new() { ChatStart = "C_START" })], ContextPresetId = id,
            Instruct = new() { Enabled = true, NamesBehavior = "always", LastOutputSequence = "L_OUTPUT" },
            InstructPresets = [new(instructId, "私有 Instruct", new() { OutputSequence = "OUTPUT" })], InstructPresetId = instructId
        };
        Assert.Equal(0, (await service.ReadAsync(owner, token)).Version);
        var saved = await service.SaveAsync(owner, new(0, draft), token); Assert.Equal(1, saved.Version);
        Assert.Equal(0, (await service.ReadAsync(peer, token)).Version);
        await using var reopened = new PlatformDbContext(options);
        var persisted = await new TavernTemplateRepository(reopened).ReadAsync(owner.Subject, token);
        Assert.Equal(JsonSerializer.Serialize(draft), JsonSerializer.Serialize(persisted.Draft));
        var renamed = draft with { ContextPresets = [draft.ContextPresets[0] with { Name = "改名仍同 ID" }] };
        saved = await service.SaveAsync(owner, new(1, renamed), token); Assert.Equal(id, saved.Draft.ContextPresetId);
        Assert.Equal(draft.Context, saved.Draft.Context);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.SaveAsync(owner, new(1, draft), token));
        await Assert.ThrowsAsync<ArgumentException>(() => service.SaveAsync(owner, new(2, renamed with { ContextPresets = [] }), token));
        await Assert.ThrowsAsync<ArgumentException>(() => service.SaveAsync(owner, new(2, renamed with { Context = new() { StoryString = "{{#if description}}" } }), token));
        Assert.Equal(2, (await service.ReadAsync(owner, token)).Version);
        directory.RevokedSubject = owner.Subject;
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.ReadAsync(owner, token));
        directory.RevokedSubject = null; sessions.RevokedSubject = owner.Subject;
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.SaveAsync(owner, new(2, draft), token));
        sessions.RevokedSubject = null;
        var cleared = await service.SaveAsync(owner, new(2, renamed with { ContextPresets = [], ContextPresetId = null }), token);
        Assert.Equal(3, cleared.Version); Assert.Empty(cleared.Draft.ContextPresets); Assert.Equal(draft.Context, cleared.Draft.Context);
        var audits = await db.AuditEvents.AsNoTracking().Where(row => row.ActorSubject == owner.Subject).ToArrayAsync(token);
        Assert.Equal(3, audits.Length); Assert.All(audits, row => { Assert.Equal("tavern.template.save", row.Action); Assert.Null(row.DetailJson); });
    }

    [NativeTavernPostgresFact]
    public async Task TemplateSavesHaveOneWinnerAndCurrentRevocationOrCancellationRollsBackSettingsAndAudit()
    {
        var token = CancellationToken.None; var options = new DbContextOptionsBuilder<PlatformDbContext>().UseNpgsql(Connection()).Options;
        await using var db = new PlatformDbContext(options); await db.Database.MigrateAsync(token);
        var owner = Actor("template-race-" + Guid.NewGuid().ToString("N"));
        async Task<bool> Save(string value)
        {
            await using var connection = new PlatformDbContext(options);
            try
            {
                await new TavernTemplateRepository(connection).SaveAsync(owner, new(0, new() { Context = new() { ChatStart = value } }),
                    DateTimeOffset.UtcNow, _ => Task.CompletedTask, token); return true;
            }
            catch (InvalidOperationException error) when (error.Message == "TAVERN_TEMPLATE_CHANGED") { return false; }
        }
        Assert.Single(await Task.WhenAll(Save("first"), Save("second")), success => success);
        var repository = new TavernTemplateRepository(db); var before = await repository.ReadAsync(owner.Subject, token);
        var command = new SaveTavernTemplateSettings(before.Version, new() { Context = new() { ChatStart = "MUST_ROLL_BACK" } });
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => repository.SaveAsync(owner, command, DateTimeOffset.UtcNow,
            _ => throw new UnauthorizedAccessException("revoked"), token));
        using var cancel = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => repository.SaveAsync(owner, command, DateTimeOffset.UtcNow,
            _ => { cancel.Cancel(); return Task.CompletedTask; }, cancel.Token));
        var after = await repository.ReadAsync(owner.Subject, token);
        Assert.Equal(JsonSerializer.Serialize(before), JsonSerializer.Serialize(after));
        Assert.Single(await db.AuditEvents.AsNoTracking().Where(row => row.ActorSubject == owner.Subject).ToArrayAsync(token));
    }

    [NativeTavernPostgresFact]
    public async Task TemplatesFreezeInRepeatableReadAndVersionOnlyWritesInvalidateContextAndTimedPreparation()
    {
        var token = CancellationToken.None; var options = new DbContextOptionsBuilder<PlatformDbContext>().UseNpgsql(Connection()).Options;
        await using var db = new PlatformDbContext(options); await db.Database.MigrateAsync(token);
        var owner = Actor("template-snapshot-" + Guid.NewGuid().ToString("N"));
        using var previews = new TavernCardImportPreviews(TimeProvider.System);
        var access = new TavernCharacters(new(UseGroup.ToString("D")), new Directory(), new Sessions(), new TavernCharacterRepository(db), TimeProvider.System, previews);
        var repository = new TavernTemplateRepository(db); var chats = new TavernConversations(access, new TavernConversationRepository(db), TimeProvider.System);
        var role = Guid.NewGuid(); await access.SaveAsync(owner, role, new(0, new("Template role", "saved description", "", "", "hello", [], "")), token);
        var chat = await chats.CreateAsync(owner, Guid.NewGuid(), new(role, "template snapshot"), token);
        var archive = await chats.ExportJsonlAsync(owner, chat.Id, chat.Version, token);
        await repository.SaveAsync(owner, new(0, new()), DateTimeOffset.UtcNow, _ => Task.CompletedTask, token);
        var source = (await new TavernConversationRepository(db).ReadContextAsync(owner.Subject, chat.Id, chat.Version, token))!;
        var inspect = new TavernContext(access, new TavernConversationRepository(db), new TavernTextTokenizer(), new(TimeProvider.System, new TavernTimeFormatterFactory()));
        var first = await inspect.InspectAsync(owner, chat.Id, chat.Version, null, 8192, "normal", token);
        using var runtime = new TavernWorldKeywordRuntimeFactory().Create(token);
        var prepared = TavernWorldActivation.EvaluateTimedConfigured(source, null, 8192, TavernTokenizer.Cl100kBase,
            runtime, new TavernTextTokenizer(), token);
        var gate = new AuthorNoteContextReadGate();
        await using var reader = new PlatformDbContext(new DbContextOptionsBuilder<PlatformDbContext>().UseNpgsql(Connection()).AddInterceptors(gate).Options);
        var reading = new TavernConversationRepository(reader).ReadContextAsync(owner.Subject, chat.Id, chat.Version, token);
        try
        {
            await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(15));
            await repository.SaveAsync(owner, new(1, source.Templates!.Draft), DateTimeOffset.UtcNow, _ => Task.CompletedTask, token);
            gate.Continue.TrySetResult();
            Assert.Equal(1, (await reading)!.Templates!.Version);
        }
        finally { gate.Continue.TrySetResult(); await reading; }
        var second = await inspect.InspectAsync(owner, chat.Id, chat.Version, null, 8192, "normal", token);
        Assert.Equal(1, first.TemplateVersion); Assert.Equal(2, second.TemplateVersion);
        Assert.Equal(first.Items, second.Items); Assert.NotEqual(first.SnapshotHash, second.SnapshotHash);
        var changed = await Assert.ThrowsAsync<InvalidOperationException>(() => new TavernWorldTimedRepository(db).CommitAsync(owner,
            chat.Id, chat.Version, prepared, null, DateTimeOffset.UtcNow, _ => Task.CompletedTask, token));
        Assert.Equal("TAVERN_WORLD_TIMED_CHANGED", changed.Message);
        Assert.Equal(archive, await chats.ExportJsonlAsync(owner, chat.Id, chat.Version, token));
    }

    [NativeTavernPostgresFact]
    public async Task TemplateMigrationCanDowngradeAndReupgradeWithoutChangingExistingCharactersOrChatArchives()
    {
        var token = CancellationToken.None; var options = new DbContextOptionsBuilder<PlatformDbContext>().UseNpgsql(Connection()).Options;
        await using var db = new PlatformDbContext(options); await db.Database.MigrateAsync(token);
        using var previews = new TavernCardImportPreviews(TimeProvider.System);
        var access = new TavernCharacters(new(UseGroup.ToString("D")), new Directory(), new Sessions(), new TavernCharacterRepository(db), TimeProvider.System, previews);
        var owner = Actor("template-migration-" + Guid.NewGuid().ToString("N")); var role = Guid.NewGuid();
        await access.SaveAsync(owner, role, new(0, new("migration role", "keep", "", "", "hello", [], "")), token);
        var chats = new TavernConversations(access, new TavernConversationRepository(db), TimeProvider.System);
        var chat = await chats.CreateAsync(owner, Guid.NewGuid(), new(role, "migration chat"), token);
        var before = await chats.ExportJsonlAsync(owner, chat.Id, chat.Version, token);
        await new TavernTemplateRepository(db).SaveAsync(owner, new(0, new()), DateTimeOffset.UtcNow, _ => Task.CompletedTask, token);
        await db.GetService<IMigrator>().MigrateAsync("TavernCharacterAuthorNotes", token);
        Assert.Equal(before, await chats.ExportJsonlAsync(owner, chat.Id, chat.Version, token));
        await db.Database.MigrateAsync(token); await db.Database.MigrateAsync(token);
        Assert.False(db.Database.HasPendingModelChanges());
        Assert.Equal(0, (await new TavernTemplateRepository(db).ReadAsync(owner.Subject, token)).Version);
        Assert.Equal(before, await chats.ExportJsonlAsync(owner, chat.Id, chat.Version, token));
        Assert.Equal("keep", (await access.GetAsync(owner, role, token)).Draft.Description);
    }
}
