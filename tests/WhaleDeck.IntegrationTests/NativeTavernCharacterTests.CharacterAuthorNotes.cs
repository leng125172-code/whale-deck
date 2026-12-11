using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using WhaleDeck.Application.Services;
using WhaleDeck.Infrastructure;
using WhaleDeck.Infrastructure.Persistence;

namespace WhaleDeck.IntegrationTests;

public sealed partial class NativeTavernCharacterTests
{
    [NativeTavernPostgresFact]
    public async Task CharacterAuthorNotesArePrivateFollowStableIdsAndComposeWithoutChangingCardsOrChatHistory()
    {
        var token = CancellationToken.None;
        var options = new DbContextOptionsBuilder<PlatformDbContext>().UseNpgsql(Connection()).Options;
        await using var db = new PlatformDbContext(options); await db.Database.MigrateAsync(token);
        using var previews = new TavernCardImportPreviews(TimeProvider.System);
        var access = CharacterNoteAccess(db, previews);
        var notes = new TavernAuthorNotes(access, new TavernAuthorNoteRepository(db), TimeProvider.System);
        var chats = new TavernConversations(access, new TavernConversationRepository(db), TimeProvider.System);
        var owner = Actor("role-note-owner-" + Guid.NewGuid().ToString("N"));
        var peer = Actor("role-note-peer-" + Guid.NewGuid().ToString("N"));
        var stranger = Actor("role-note-stranger-" + Guid.NewGuid().ToString("N"));
        var role = Guid.NewGuid(); var draft = new TavernCharacterDraft("Role", "", "", "", "literal {{user}}", [], "");
        await access.SaveAsync(owner, role, new(0, draft), token); await access.SaveAsync(peer, role, new(0, draft with { Name = "Peer" }), token);
        await notes.SaveAsync(owner, new(0, new("CHAT", 1, 1, 0), true), token);
        var initial = await notes.ReadCharacterAsync(owner, role, token);
        Assert.Equal(new(role, 1, 0, new("")), initial);
        await notes.SaveCharacterAsync(peer, role, new(0, 1, new("FOREIGN_PRIVATE", true)), token);
        var cardBefore = JsonSerializer.Serialize((await access.GetAsync(owner, role, token)).Draft);
        var chat = await chats.CreateAsync(owner, Guid.NewGuid(), new(role, "private role note"), token);
        var historyBefore = await chats.ExportJsonlAsync(owner, chat.Id, chat.Version, token);
        var context = new TavernContext(access, new TavernConversationRepository(db), new TavernTextTokenizer(), new(TimeProvider.System, new TavernTimeFormatterFactory()));
        long version = 0;
        foreach (var position in new[] { 0, 1, 2 })
        {
            var current = await notes.SaveCharacterAsync(owner, role, new(version, 1, new("OWNER {{char}}", true, position)), token);
            version = current.Version; Assert.Equal(1, current.CharacterVersion);
            var inspected = await context.InspectAsync(owner, chat.Id, chat.Version, null, 8192, "normal", token);
            Assert.Equal(version, inspected.AuthorNote!.CharacterSettingsVersion); Assert.True(inspected.AuthorNote.CharacterEnabled);
            var text = Assert.Single(inspected.Items, item => item.Kind == "author-note").Content;
            Assert.Equal(position == 0 ? "OWNER Role" : position == 1 ? "OWNER Role\nCHAT" : "CHAT\nOWNER Role", text);
            Assert.DoesNotContain("FOREIGN_PRIVATE", text, StringComparison.Ordinal);
        }
        Assert.Equal(cardBefore, JsonSerializer.Serialize((await access.GetAsync(owner, role, token)).Draft));
        Assert.Equal(historyBefore, await chats.ExportJsonlAsync(owner, chat.Id, chat.Version, token));
        await Assert.ThrowsAsync<KeyNotFoundException>(() => notes.ReadCharacterAsync(stranger, role, token));
        await Assert.ThrowsAsync<KeyNotFoundException>(() => notes.SaveCharacterAsync(stranger, role, new(0, 1, new("blocked", true)), token));
        var renamed = await access.SaveAsync(owner, role, new(1, draft with { Name = "Renamed" }), token);
        Assert.Equal(version, (await notes.ReadCharacterAsync(owner, role, token)).Version);
        Assert.Equal("TAVERN_CHARACTER_AUTHOR_NOTE_CHANGED", (await Assert.ThrowsAsync<InvalidOperationException>(() =>
            notes.SaveCharacterAsync(owner, role, new(version, 1, new("stale")), token))).Message);
        var copy = await access.CopyAsync(owner, role, new(Guid.NewGuid(), renamed.Version, "Independent copy"), token);
        Assert.Equal(new(copy.Id, copy.Version, 0, new("")), await notes.ReadCharacterAsync(owner, copy.Id, token));
        await access.DeleteAsync(owner, role, renamed.Version, token);
        await Assert.ThrowsAsync<KeyNotFoundException>(() => notes.ReadCharacterAsync(owner, role, token));
        await Assert.ThrowsAsync<KeyNotFoundException>(() => notes.SaveCharacterAsync(owner, role, new(version, renamed.Version, new("recreate")), token));
        Assert.Equal("", await db.Database.SqlQuery<string>($"SELECT content AS \"Value\" FROM tavern_character_author_notes WHERE owner_subject={owner.Subject} AND character_id={role}").SingleAsync(token));
        Assert.Equal("FOREIGN_PRIVATE", (await notes.ReadCharacterAsync(peer, role, token)).Draft.Content);
        var audits = await db.AuditEvents.AsNoTracking().Where(row => row.ActorSubject == owner.Subject && row.Action == "tavern.author-note.character").ToArrayAsync(token);
        Assert.Equal(3, audits.Length); Assert.All(audits, row => { Assert.Null(row.DetailJson); Assert.Equal(role.ToString("D"), row.TargetId); });
    }

    [NativeTavernPostgresFact]
    public async Task CharacterAuthorNoteRacesCommitDenialAndActualRowLockTimeoutLeaveNoPartialConfigurationOrAudit()
    {
        var token = CancellationToken.None;
        var options = new DbContextOptionsBuilder<PlatformDbContext>().UseNpgsql(Connection()).Options;
        await using var db = new PlatformDbContext(options); await db.Database.MigrateAsync(token);
        using var previews = new TavernCardImportPreviews(TimeProvider.System);
        var actor = Actor("role-note-race-" + Guid.NewGuid().ToString("N")); var role = Guid.NewGuid();
        await CharacterNoteAccess(db, previews).SaveAsync(actor, role, new(0, new("Race", "", "", "", "", [], "")), token);
        async Task<bool> Save(string content)
        {
            await using var writer = new PlatformDbContext(options);
            try
            {
                await new TavernAuthorNoteRepository(writer).SaveCharacterAsync(actor, role, new(0, 1, new(content, true)), DateTimeOffset.UtcNow, _ => Task.CompletedTask, token);
                return true;
            }
            catch (InvalidOperationException error) when (error.Message == "TAVERN_CHARACTER_AUTHOR_NOTE_CHANGED") { return false; }
        }
        Assert.Single(await Task.WhenAll(Save("first"), Save("second")), result => result);
        var repository = new TavernAuthorNoteRepository(db); var before = await repository.ReadCharacterAsync(actor.Subject, role, token);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => repository.SaveCharacterAsync(actor, role, new(1, 1, new("ROLLBACK", true)),
            DateTimeOffset.UtcNow, _ => throw new UnauthorizedAccessException("revoked"), token));
        Assert.Equal(before, await repository.ReadCharacterAsync(actor.Subject, role, token));
        using (var cancel = new CancellationTokenSource())
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => repository.SaveCharacterAsync(actor, role, new(1, 1, new("CANCELLED", true)),
                DateTimeOffset.UtcNow, _ => { cancel.Cancel(); return Task.CompletedTask; }, cancel.Token));
        await using (var blocker = new PlatformDbContext(options))
        await using (var transaction = await blocker.Database.BeginTransactionAsync(token))
        {
            await blocker.Database.ExecuteSqlInterpolatedAsync($"SELECT id FROM tavern_characters WHERE owner_subject={actor.Subject} AND id={role} FOR UPDATE", token);
            var busy = await Assert.ThrowsAsync<InvalidOperationException>(() => repository.SaveCharacterAsync(actor, role, new(1, 1, new("BUSY", true)),
                DateTimeOffset.UtcNow, _ => Task.CompletedTask, token));
            Assert.Equal("TAVERN_AUTHOR_NOTE_BUSY", busy.Message);
            await transaction.RollbackAsync(token);
        }
        Assert.Equal(before, await repository.ReadCharacterAsync(actor.Subject, role, token));
        Assert.Single(await db.AuditEvents.AsNoTracking().Where(row => row.ActorSubject == actor.Subject && row.Action == "tavern.author-note.character").ToArrayAsync(token));
    }

    [NativeTavernPostgresFact]
    public async Task CharacterAuthorNoteBudgetRollsBackBothWriteAndAuditAndRecoversAfterExplicitClearing()
    {
        var token = CancellationToken.None;
        var options = new DbContextOptionsBuilder<PlatformDbContext>().UseNpgsql(Connection()).Options;
        await using var db = new PlatformDbContext(options); await db.Database.MigrateAsync(token);
        using var previews = new TavernCardImportPreviews(TimeProvider.System);
        var owner = Actor("role-note-budget-" + Guid.NewGuid().ToString("N")); var role = Guid.NewGuid();
        await CharacterNoteAccess(db, previews).SaveAsync(owner, role, new(0, new("Budget", "", "", "", "", [], "")), token);
        // Seed valid private rows to exercise the independent note-storage boundary, not card creation quotas.
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO tavern_characters
            SELECT (jsonb_populate_record(NULL::tavern_characters,to_jsonb(c)||jsonb_build_object('id',gen_random_uuid()))).*
            FROM tavern_characters c CROSS JOIN generate_series(1,256) WHERE c.owner_subject={owner.Subject} AND c.id={role}
            """, token);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO tavern_character_author_notes(owner_subject,character_id,version,content,enabled,position)
            SELECT owner_subject,id,1,repeat('x',65536),true,0 FROM tavern_characters WHERE owner_subject={owner.Subject} AND id<>{role}
            """, token);
        var repository = new TavernAuthorNoteRepository(db);
        var failed = await Assert.ThrowsAsync<InvalidOperationException>(() => repository.SaveCharacterAsync(owner, role, new(0, 1, new("over budget", true)),
            DateTimeOffset.UtcNow, _ => Task.CompletedTask, token));
        Assert.Equal("TAVERN_AUTHOR_NOTE_BUDGET", failed.Message);
        Assert.Equal(0, (await repository.ReadCharacterAsync(owner.Subject, role, token)).Version);
        Assert.Empty(await db.AuditEvents.AsNoTracking().Where(row => row.ActorSubject == owner.Subject && row.Action == "tavern.author-note.character").ToArrayAsync(token));
        var old = await db.Database.SqlQuery<Guid>($"SELECT character_id AS \"Value\" FROM tavern_character_author_notes WHERE owner_subject={owner.Subject} ORDER BY character_id LIMIT 1").SingleAsync(token);
        await repository.SaveCharacterAsync(owner, old, new(1, 1, new("")), DateTimeOffset.UtcNow, _ => Task.CompletedTask, token);
        var saved = await repository.SaveCharacterAsync(owner, role, new(0, 1, new("after clearing", true)), DateTimeOffset.UtcNow, _ => Task.CompletedTask, token);
        Assert.Equal(1, saved.Version); Assert.Equal("after clearing", saved.Draft.Content);
    }

    [NativeTavernPostgresFact]
    public async Task CharacterAuthorNoteMigrationEnforcesOwnerForeignKeysAndBoundsAndRetainsEarlierChatDataAcrossDowngrade()
    {
        var token = CancellationToken.None;
        var options = new DbContextOptionsBuilder<PlatformDbContext>().UseNpgsql(Connection()).Options;
        await using var db = new PlatformDbContext(options); await db.Database.MigrateAsync(token);
        Assert.False(db.Database.HasPendingModelChanges());
        using var previews = new TavernCardImportPreviews(TimeProvider.System);
        var actor = Actor("role-note-migration-" + Guid.NewGuid().ToString("N")); var role = Guid.NewGuid();
        var access = CharacterNoteAccess(db, previews); var notes = new TavernAuthorNotes(access, new TavernAuthorNoteRepository(db), TimeProvider.System);
        await access.SaveAsync(actor, role, new(0, new("Migration", "", "", "", "history {{char}}", [], "")), token);
        var defaults = await notes.SaveAsync(actor, new(0, new("default")), token);
        var chats = new TavernConversations(access, new TavernConversationRepository(db), TimeProvider.System);
        var chat = await chats.CreateAsync(actor, Guid.NewGuid(), new(role, "retained"), token);
        var history = await chats.ExportJsonlAsync(actor, chat.Id, chat.Version, token);
        await notes.SaveCharacterAsync(actor, role, new(0, 1, new("role", true)), token);
        var invalidPosition = await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlInterpolatedAsync($"UPDATE tavern_character_author_notes SET position=3 WHERE owner_subject={actor.Subject} AND character_id={role}", token));
        Assert.Equal(PostgresErrorCodes.CheckViolation, invalidPosition.SqlState);
        var invalidContent = await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlInterpolatedAsync($"UPDATE tavern_character_author_notes SET content=repeat('x',65537) WHERE owner_subject={actor.Subject} AND character_id={role}", token));
        Assert.Equal(PostgresErrorCodes.CheckViolation, invalidContent.SqlState);
        var other = actor.Subject + "-foreign";
        var foreign = await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO tavern_character_author_notes(owner_subject,character_id,version,content,enabled,position) VALUES ({other},{role},1,'',false,0)", token));
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, foreign.SqlState);
        await db.GetService<IMigrator>().MigrateAsync("20261210215919_TavernAuthorNoteSettings", token);
        Assert.Equal(defaults, await notes.ReadAsync(actor, token));
        Assert.Equal(history, await chats.ExportJsonlAsync(actor, chat.Id, chat.Version, token));
        await db.Database.MigrateAsync(token);
        Assert.False(db.Database.HasPendingModelChanges());
        Assert.Equal(new(role, 1, 0, new("")), await notes.ReadCharacterAsync(actor, role, token));
        Assert.Equal(defaults, await notes.ReadAsync(actor, token));
        Assert.Equal(history, await chats.ExportJsonlAsync(actor, chat.Id, chat.Version, token));
    }

    private static TavernCharacters CharacterNoteAccess(PlatformDbContext db, TavernCardImportPreviews previews) =>
        new(new(UseGroup.ToString("D")), new Directory(), new Sessions(), new TavernCharacterRepository(db), TimeProvider.System, previews);
}
