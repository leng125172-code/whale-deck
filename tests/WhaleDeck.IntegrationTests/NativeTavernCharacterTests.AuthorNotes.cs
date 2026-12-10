using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using WhaleDeck.Application.Models;
using WhaleDeck.Application.Services;
using WhaleDeck.Infrastructure.Persistence;

namespace WhaleDeck.IntegrationTests;

public sealed partial class NativeTavernCharacterTests
{
    [NativeTavernPostgresFact]
    public async Task AuthorNoteDefaultsFreezeForNewImportsAndBranchesWhilePrivateEditsPreserveArchives()
    {
        var token = CancellationToken.None;
        var options = new DbContextOptionsBuilder<PlatformDbContext>().UseNpgsql(Connection()).Options;
        await using var db = new PlatformDbContext(options);
        await db.Database.MigrateAsync(token);
        Assert.False(db.Database.HasPendingModelChanges());
        var directory = new Directory(); var sessions = new Sessions();
        using var previews = new TavernCardImportPreviews(TimeProvider.System);
        var access = new TavernCharacters(new(UseGroup.ToString("D")), directory, sessions, new TavernCharacterRepository(db), TimeProvider.System, previews);
        var notes = new TavernAuthorNotes(access, new TavernAuthorNoteRepository(db), TimeProvider.System);
        var chats = new TavernConversations(access, new TavernConversationRepository(db), TimeProvider.System);
        var owner = Actor("note-owner-" + Guid.NewGuid().ToString("N"));
        var other = Actor("note-other-" + Guid.NewGuid().ToString("N"));
        Assert.Equal(TavernAuthorNotes.Empty, await notes.ReadAsync(owner, token));
        var initial = new TavernAuthorNoteDraft("PRIVATE_DEFAULT_0 {{char}}", 3, 2, 8, 1);
        var defaults = await notes.SaveAsync(owner, new(0, initial, true), token);
        Assert.Equal(1, defaults.Version); Assert.True(defaults.AllowWorldScan);
        Assert.Equal(TavernAuthorNotes.Empty, await notes.ReadAsync(other, token));
        var role = Guid.NewGuid();
        await access.SaveAsync(owner, role, new(0, new("note role", "", "", "", "", [], "")), token);
        var chat = await chats.CreateAsync(owner, Guid.NewGuid(), new(role, "note chat"), token);
        Assert.Equal(initial, (await notes.ReadChatAsync(owner, chat.Id, chat.Version, token)).Draft);
        var later = await notes.SaveAsync(owner, new(1, new("PRIVATE_DEFAULT_1", 1, 1, 4, 0)), token);
        Assert.Equal(2, later.Version); Assert.False(later.AllowWorldScan);
        Assert.Equal(initial, (await notes.ReadChatAsync(owner, chat.Id, chat.Version, token)).Draft);
        var second = await chats.CreateAsync(owner, Guid.NewGuid(), new(role, "later chat"), token);
        Assert.Equal(later.Draft, (await notes.ReadChatAsync(owner, second.Id, second.Version, token)).Draft);
        const string archive = """
            {"user_name":"owner","character_name":"role","root_vendor":{"value":42},"chat_metadata":{"note_prompt":"","note_interval":0,"vendor":{"opaque":true}}}
            {"is_user":true,"mes":"saved {{time}}","extra":{"isSmallSys":true},"is_system":true}
            """;
        await using var stream = new MemoryStream(Encoding.UTF8.GetBytes(archive));
        var imported = await chats.ImportJsonlAsync(owner, Guid.NewGuid(), role, stream, token);
        Assert.Equal(new("", 0, 1, 4, 0), (await notes.ReadChatAsync(owner, imported.Id, imported.Version, token)).Draft);
        var draft = new TavernAuthorNoteDraft("PRIVATE_CHAT {{user}}", 7, 0, 0, 2);
        var changed = await notes.SaveChatAsync(owner, imported.Id, new(imported.Version, draft), token);
        Assert.Equal(imported.Version + 1, changed.ConversationVersion);
        await using var reopened = new PlatformDbContext(options);
        var persisted = await new TavernAuthorNoteRepository(reopened).ReadChatAsync(owner.Subject, imported.Id, changed.ConversationVersion, token);
        Assert.Equal(draft, persisted.Draft);
        var bytes = await chats.ExportJsonlAsync(owner, imported.Id, changed.ConversationVersion, token);
        var lines = Encoding.UTF8.GetString(bytes).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        using var exported = JsonDocument.Parse(lines[0]);
        Assert.Equal(42, exported.RootElement.GetProperty("root_vendor").GetProperty("value").GetInt32());
        Assert.True(exported.RootElement.GetProperty("chat_metadata").GetProperty("vendor").GetProperty("opaque").GetBoolean());
        Assert.Equal(draft, TavernAuthorNoteMetadata.Read(lines[0]));
        using var message = JsonDocument.Parse(lines[1]);
        Assert.Equal("saved {{time}}", message.RootElement.GetProperty("mes").GetString());
        Assert.True(message.RootElement.GetProperty("extra").GetProperty("isSmallSys").GetBoolean());
        var detail = await chats.ReadAsync(owner, imported.Id, null, null, token);
        var branch = await chats.CreateBranchAsync(owner, imported.Id, Guid.NewGuid(),
            new(ExpectedVersion: changed.ConversationVersion, MessageId: Assert.Single(detail.Messages).Id,
                Title: "note branch", Kind: "branch"), token);
        Assert.Equal(draft, (await notes.ReadChatAsync(owner, branch.Id, branch.Version, token)).Draft);
        await Assert.ThrowsAsync<KeyNotFoundException>(() => notes.ReadChatAsync(other, imported.Id, changed.ConversationVersion, token));
        await Assert.ThrowsAsync<KeyNotFoundException>(() => notes.SaveChatAsync(other, imported.Id, new(changed.ConversationVersion, draft), token));
        await Assert.ThrowsAsync<InvalidOperationException>(() => notes.SaveChatAsync(owner, imported.Id, new(imported.Version, draft), token));
        directory.RevokedSubject = owner.Subject;
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => notes.ReadAsync(owner, token));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => notes.ReadChatAsync(owner, imported.Id, changed.ConversationVersion, token));
        directory.RevokedSubject = null;
        sessions.RevokedSubject = owner.Subject;
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => notes.SaveAsync(owner, new(later.Version, initial), token));
        sessions.RevokedSubject = null;
        var audits = await reopened.AuditEvents.AsNoTracking().Where(row => row.ActorSubject == owner.Subject &&
            row.Action.StartsWith("tavern.author-note.")).ToArrayAsync(token);
        Assert.Equal(3, audits.Length);
        Assert.All(audits, row => { Assert.Null(row.DetailJson); Assert.DoesNotContain("PRIVATE_", row.TargetId, StringComparison.Ordinal); });
    }

    [NativeTavernPostgresFact]
    public async Task AuthorNoteWritesHaveOneWinnerAndCommitTimeDenialRollsBackConfigurationAndAudit()
    {
        var token = CancellationToken.None;
        var options = new DbContextOptionsBuilder<PlatformDbContext>().UseNpgsql(Connection()).Options;
        await using var db = new PlatformDbContext(options);
        await db.Database.MigrateAsync(token);
        var actor = Actor("note-concurrent-" + Guid.NewGuid().ToString("N"));
        async Task<bool> SaveDefault(string content)
        {
            await using var connection = new PlatformDbContext(options);
            try
            {
                await new TavernAuthorNoteRepository(connection).SaveAsync(actor, new(0, new(content)), DateTimeOffset.UtcNow, _ => Task.CompletedTask, token);
                return true;
            }
            catch (InvalidOperationException error) when (error.Message == "TAVERN_AUTHOR_NOTE_CHANGED") { return false; }
        }
        var results = await Task.WhenAll(SaveDefault("first"), SaveDefault("second"));
        Assert.Single(results, success => success);
        var repository = new TavernAuthorNoteRepository(db);
        var before = await repository.ReadAsync(actor.Subject, token);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => repository.SaveAsync(actor, new(before.Version, new("MUST_ROLL_BACK")),
            DateTimeOffset.UtcNow, _ => throw new UnauthorizedAccessException("revoked"), token));
        Assert.Equal(before, await repository.ReadAsync(actor.Subject, token));
        Assert.Single(await db.AuditEvents.AsNoTracking().Where(row => row.ActorSubject == actor.Subject).ToArrayAsync(token));
    }

    [NativeTavernPostgresFact]
    public async Task AuthorNoteChatReadsAreSqlBoundedAndFailedCommitDoesNotTouchHistoryOrAudit()
    {
        var token = CancellationToken.None;
        var options = new DbContextOptionsBuilder<PlatformDbContext>().UseNpgsql(Connection()).Options;
        await using var db = new PlatformDbContext(options);
        await db.Database.MigrateAsync(token);
        var actor = Actor("note-rollback-" + Guid.NewGuid().ToString("N"));
        using var previews = new TavernCardImportPreviews(TimeProvider.System);
        var access = new TavernCharacters(new(UseGroup.ToString("D")), new Directory(), new Sessions(), new TavernCharacterRepository(db), TimeProvider.System, previews);
        var chats = new TavernConversations(access, new TavernConversationRepository(db), TimeProvider.System);
        var role = Guid.NewGuid();
        await access.SaveAsync(actor, role, new(0, new("rollback", "", "", "", "", [], "")), token);
        var chat = await chats.CreateAsync(actor, Guid.NewGuid(), new(role, "rollback chat"), token);
        var repository = new TavernAuthorNoteRepository(db);
        var before = await chats.ExportJsonlAsync(actor, chat.Id, chat.Version, token);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => repository.SaveChatAsync(actor, chat.Id, new(chat.Version, new("MUST_ROLL_BACK")),
            DateTimeOffset.UtcNow, _ => throw new UnauthorizedAccessException("revoked"), token));
        Assert.Equal(before, await chats.ExportJsonlAsync(actor, chat.Id, chat.Version, token));
        Assert.Empty(await db.AuditEvents.AsNoTracking().Where(row => row.ActorSubject == actor.Subject && row.Action == "tavern.author-note.chat").ToArrayAsync(token));
        var oversized = "{\"chat_metadata\":{\"vendor\":\"" + new string('x', TavernChatJsonl.MaximumBytes) + "\"}}";
        await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE tavern_conversations SET header_json=CAST({oversized} AS jsonb) WHERE owner_subject={actor.Subject} AND id={chat.Id}", token);
        var error = await Assert.ThrowsAsync<ArgumentException>(() => repository.ReadChatAsync(actor.Subject, chat.Id, chat.Version, token));
        Assert.Equal("TAVERN_AUTHOR_NOTE_LIMIT", error.Message);
        await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE tavern_conversations SET header_json=NULL WHERE owner_subject={actor.Subject} AND id={chat.Id}", token);
        Assert.Equal(new(), (await repository.ReadChatAsync(actor.Subject, chat.Id, chat.Version, token)).Draft);
        var secondChat = await chats.CreateAsync(actor, Guid.NewGuid(), new(role, "chat concurrency"), token);
        async Task<bool> SaveChat(string text)
        {
            await using var connection = new PlatformDbContext(options);
            try
            {
                await new TavernAuthorNoteRepository(connection).SaveChatAsync(actor, secondChat.Id, new(secondChat.Version, new(text)),
                    DateTimeOffset.UtcNow, _ => Task.CompletedTask, token);
                return true;
            }
            catch (InvalidOperationException changed) when (changed.Message == "TAVERN_CHAT_VERSION_CHANGED") { return false; }
        }
        Assert.Single(await Task.WhenAll(SaveChat("first"), SaveChat("second")), success => success);
    }
}
