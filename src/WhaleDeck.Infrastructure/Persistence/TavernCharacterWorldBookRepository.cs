using System.Data;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using WhaleDeck.Application.Models;
using WhaleDeck.Application.Services;

namespace WhaleDeck.Infrastructure.Persistence;

public sealed class TavernCharacterWorldBookRepository(PlatformDbContext db) : ITavernCharacterWorldBookRepository
{
    public Task<TavernEmbeddedWorldBookPreview> ReadAsync(string owner, Guid character, CancellationToken token) =>
        db.Database.CreateExecutionStrategy().ExecuteAsync<TavernEmbeddedWorldBookPreview>(async _ =>
        {
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, token);
            var role = await db.TavernCharacters.AsNoTracking().Where(row => row.OwnerSubject == owner && row.Id == character && !row.Deleted)
                .Select(row => new { row.Version, row.Name, row.SourceCardJson }).SingleOrDefaultAsync(token)
                ?? throw Missing();
            var binding = await db.TavernWorldBookBindings.AsNoTracking().SingleOrDefaultAsync(row =>
                row.OwnerSubject == owner && row.Scope == "character" && row.TargetId == character, token);
            var result = TavernCharacterWorldBooks.Preview(character, role.Version, binding?.Version ?? 0, binding?.PrimaryBookId, role.Name, role.SourceCardJson);
            await transaction.CommitAsync(token);
            return result;
        }, token);

    public Task<TavernExtractedWorldBook> ExtractAsync(TerminalActor actor, Guid character, ExtractTavernCharacterWorldBook command,
        DateTimeOffset now, Func<CancellationToken, Task> authorize, CancellationToken token) =>
        db.Database.CreateExecutionStrategy().ExecuteAsync<TavernExtractedWorldBook>(async _ =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(token);
            await TavernWorldBookRepository.LockBudgetAsync(db, actor.Subject, token);
            var role = (await db.TavernCharacters.FromSqlInterpolated($"SELECT * FROM tavern_characters WHERE owner_subject = {actor.Subject} AND id = {character} AND NOT deleted FOR UPDATE")
                .AsNoTracking().ToArrayAsync(token)).SingleOrDefault() ?? throw Missing();
            var binding = await db.TavernWorldBookBindings.SingleOrDefaultAsync(row =>
                row.OwnerSubject == actor.Subject && row.Scope == "character" && row.TargetId == character, token);
            if (role.Version != command.CharacterVersion || (binding?.Version ?? 0) != command.BindingVersion) throw Changed();
            var embedded = TavernCharacterBook.Embedded(role.SourceCardJson) ?? throw new KeyNotFoundException("TAVERN_CHARACTER_BOOK_NOT_FOUND");
            var draft = TavernCharacterBook.Read(embedded, command.Name!);
            var ids = binding?.Ids() ?? [];
            if (ids.Length >= TavernWorldBooks.MaximumBooks ||
                await db.TavernWorldBooks.CountAsync(row => row.OwnerSubject == actor.Subject && !row.Deleted, token) >= TavernWorldBooks.MaximumBooks)
                throw new InvalidOperationException("TAVERN_WORLDBOOK_BUDGET");
            if (await db.TavernWorldBooks.AnyAsync(row => row.OwnerSubject == actor.Subject && row.Id == command.BookId, token))
                throw new InvalidOperationException("TAVERN_WORLDBOOK_ID_USED");
            var book = new TavernWorldBookRecord
            {
                OwnerSubject = actor.Subject,
                Id = command.BookId,
                Version = 1,
                Name = draft.Name!,
                EntryCount = draft.Entries!.Length,
                DraftJson = JsonSerializer.Serialize(draft),
                CreatedAtUtc = now,
                UpdatedAtUtc = now
            };
            db.TavernWorldBooks.Add(book);
            if (binding is null)
            {
                binding = new() { OwnerSubject = actor.Subject, Scope = "character", TargetId = character };
                db.TavernWorldBookBindings.Add(binding);
            }
            binding.BookIds = JsonSerializer.Serialize<Guid[]>([.. ids, command.BookId]);
            binding.PrimaryBookId = command.BookId;
            binding.Version = checked(command.BindingVersion + 1);
            Audit(actor, "tavern.worldbook.extract", "tavern-worldbook", command.BookId.ToString("D"), now);
            Audit(actor, "tavern.worldbook.bind", "tavern-worldbook-binding", "character:" + character.ToString("D"), now);
            await db.SaveChangesAsync(token);
            await authorize(token);
            await transaction.CommitAsync(token);
            return new(book.Id, book.Version, role.Version, binding.Version, book.Name, book.EntryCount);
        }, token);

    private void Audit(TerminalActor actor, string action, string type, string id, DateTimeOffset now) => db.AuditEvents.Add(new()
    { ActorSubject = actor.Subject, Action = action, TargetType = type, TargetId = id, TraceId = actor.TraceId, SourceIp = actor.SourceIp, OccurredAtUtc = now });
    private static KeyNotFoundException Missing() => new("TAVERN_CHARACTER_NOT_FOUND");
    private static InvalidOperationException Changed() => new("TAVERN_WORLDBOOK_CHANGED");
}
