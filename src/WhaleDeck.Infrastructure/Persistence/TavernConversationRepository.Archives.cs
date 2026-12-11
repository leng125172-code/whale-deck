using System.Data;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using WhaleDeck.Application.Models;
using WhaleDeck.Application.Services;

namespace WhaleDeck.Infrastructure.Persistence;

public sealed partial class TavernConversationRepository
{
    public Task<byte[]> ExportJsonlAsync(string owner, Guid id, long version, CancellationToken token) =>
        db.Database.CreateExecutionStrategy().ExecuteAsync<byte[]>(async _ =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, token);
            var chat = await Conversations(owner).AsNoTracking().SingleOrDefaultAsync(row => row.Id == id, token)
                ?? throw new KeyNotFoundException("TAVERN_CHAT_NOT_FOUND");
            CheckVersion(chat, version);
            using var output = new MemoryStream();
            var binding = await db.TavernWorldBookBindings.AsNoTracking().SingleOrDefaultAsync(row => row.OwnerSubject == owner && row.Scope == "chat" && row.TargetId == id, token);
            Write(TavernChatJsonl.Header(chat.View(), chat.HeaderJson, binding?.Ids(), TavernChoiceMacros.ExportSeed(chat.MacroOriginId, chat.HeaderJson, token)));
            var rows = Messages(owner, id).AsNoTracking().Where(row => !row.Deleted).OrderBy(row => row.Position).ThenBy(row => row.Id);
            var count = 0;
            await foreach (var message in rows.AsAsyncEnumerable().WithCancellation(token))
            {
                if (++count > TavernChatJsonl.MaximumMessages) throw new ArgumentException("TAVERN_CHAT_ARCHIVE_LIMIT");
                Write(TavernChatJsonl.Message(message.SourceJson, message.Speaker,
                    message.Speaker == "user" ? "我" : chat.CharacterName, message.Text, message.Excluded, message.CreatedAtUtc, message.Identity()));
            }
            await transaction.CommitAsync(token);
            return output.ToArray();

            void Write(string json)
            {
                var bytes = Encoding.UTF8.GetBytes(json + "\n");
                if (output.Length + bytes.Length > TavernChatJsonl.MaximumBytes)
                    throw new ArgumentException("TAVERN_CHAT_ARCHIVE_LIMIT");
                output.Write(bytes);
            }
        }, token);

    public Task<TavernConversation> ImportJsonlAsync(TerminalActor actor, Guid id, Guid character, TavernChatArchive archive,
        DateTimeOffset now, Func<CancellationToken, Task> authorize, CancellationToken token)
    {
        if (archive.Messages is not { Length: <= TavernChatJsonl.MaximumMessages }) throw new ArgumentException("TAVERN_CHAT_ARCHIVE_INVALID");
        var frozen = archive with { Messages = archive.Messages.ToArray() };
        return WriteAsync(async () =>
        {
            var existing = await db.TavernConversations.AsNoTracking()
                .SingleOrDefaultAsync(row => row.OwnerSubject == actor.Subject && row.Id == id, token);
            if (existing is not null)
            {
                if (!existing.Deleted && existing.ImportDigest == frozen.Digest && existing.CharacterId == character)
                    return existing.View();
                throw new InvalidOperationException("TAVERN_CHAT_ID_USED");
            }
            await TavernWorldBookRepository.LockBudgetAsync(db, actor.Subject, token);
            var personas = await ReadPersonaForWriteAsync(actor.Subject, token);
            var noteDefaults = await TavernAuthorNoteRepository.DefaultsAsync(db, actor.Subject, token);
            var characters = await db.Database.SqlQuery<CharacterOpening>($"""
                SELECT name AS "Name", greeting AS "Greeting", alternate_greetings AS "AlternateGreetings" FROM tavern_characters
                WHERE owner_subject = {actor.Subject} AND id = {character} AND NOT deleted
                FOR SHARE
                """).ToArrayAsync(token);
            var selected = characters.SingleOrDefault() ?? throw new KeyNotFoundException("TAVERN_CHARACTER_NOT_FOUND");
            var chat = new TavernConversationRecord
            {
                OwnerSubject = actor.Subject,
                Id = id,
                MacroOriginId = id,
                CharacterId = character,
                CharacterName = selected.Name,
                Title = frozen.Title,
                CreatedAtUtc = frozen.CreatedAtUtc,
                UpdatedAtUtc = now,
                LastActivityAtUtc = now,
                HeaderJson = TavernAuthorNoteMetadata.FreezeDefaults(frozen.HeaderJson, noteDefaults.Draft, token),
                ImportDigest = frozen.Digest
            };
            var linked = TavernChatJsonl.StoredPersonaId(frozen.HeaderJson);
            if (linked.HasValue && personas.Draft.Personas!.Any(item => item.Id == linked)) chat.PersonaId = linked;
            AutoLockPersona(chat, personas);
            db.TavernConversations.Add(chat);
            var sourceBooks = TavernChatJsonl.StoredWorldBookIds(frozen.HeaderJson);
            var ownedBooks = await db.TavernWorldBooks.AsNoTracking()
                .Where(row => row.OwnerSubject == actor.Subject && !row.Deleted && sourceBooks.Contains(row.Id)).Select(row => row.Id).ToArrayAsync(token);
            if (ownedBooks.Length > 0)
                db.TavernWorldBookBindings.Add(new() { OwnerSubject = actor.Subject, Scope = "chat", TargetId = id, Version = 1, BookIds = JsonSerializer.Serialize(ownedBooks) });
            long position = 0;
            foreach (var source in frozen.Messages)
            {
                var message = NewMessage(chat, Guid.NewGuid(), ++position, source.Speaker, source.Text, source.CreatedAtUtc, source.Excluded);
                message.SourceJson = source.SourceJson;
                db.TavernMessages.Add(message);
            }
            Audit(actor, id, "import-jsonl", now);
            await SaveAsync(token);
            return chat.View();
        }, authorize, token);
    }
}
