using Microsoft.EntityFrameworkCore;
using WhaleDeck.Application.Models;
using WhaleDeck.Application.Services;

namespace WhaleDeck.Infrastructure.Persistence;

public sealed partial class TavernCharacterRepository
{
    private Task<TavernCharacter> CreateCopyAsync(TerminalActor actor, Guid id, TavernCharacterDraft draft,
        DateTimeOffset now, TavernCardContent? card, TavernCharacterOrganization? organization,
        TavernCharacterCopySource source, Func<CancellationToken, Task> authorize, CancellationToken token) =>
        db.Database.CreateExecutionStrategy().ExecuteAsync<TavernCharacter>(async _ =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(token);
            // All card/rule writers take this owner lock before any character row lock.
            await TavernRegexSettingsRepository.LockOwnerAsync(db, actor.Subject, token);
            await TavernWorldBookRepository.LockBudgetAsync(db, actor.Subject, token);
            var original = (await db.TavernCharacters.FromSqlInterpolated($"SELECT * FROM tavern_characters WHERE owner_subject = {actor.Subject} AND id = {source.CharacterId} AND NOT deleted FOR UPDATE")
                .AsNoTracking().ToArrayAsync(token)).SingleOrDefault() ?? throw new KeyNotFoundException("TAVERN_CHARACTER_NOT_FOUND");
            if (original.Version != source.CharacterVersion) throw new InvalidOperationException("TAVERN_CHARACTER_VERSION_CHANGED");
            var binding = await db.TavernWorldBookBindings.AsNoTracking().SingleOrDefaultAsync(row =>
                row.OwnerSubject == actor.Subject && row.Scope == "character" && row.TargetId == source.CharacterId, token);
            if ((binding?.Version ?? 0) != source.BindingVersion) throw new InvalidOperationException("TAVERN_WORLDBOOK_CHANGED");
            if (binding is not null)
            {
                var ids = binding.Ids();
                if (await db.TavernWorldBooks.CountAsync(row => row.OwnerSubject == actor.Subject && !row.Deleted && ids.Contains(row.Id), token) != ids.Length)
                    throw new InvalidOperationException("TAVERN_WORLDBOOK_CHANGED");
            }
            var result = await CreateAsync(actor, id, draft, now, "tavern.character.copy", token, card, organization);
            if (binding is not null)
            {
                db.TavernWorldBookBindings.Add(new()
                {
                    OwnerSubject = actor.Subject,
                    Scope = "character",
                    TargetId = id,
                    Version = 1,
                    BookIds = binding.BookIds,
                    PrimaryBookId = binding.PrimaryBookId
                });
                db.AuditEvents.Add(new()
                {
                    ActorSubject = actor.Subject,
                    Action = "tavern.worldbook.bind",
                    TargetType = "tavern-worldbook-binding",
                    TargetId = "character:" + id.ToString("D"),
                    TraceId = actor.TraceId,
                    SourceIp = actor.SourceIp,
                    OccurredAtUtc = now
                });
                await db.SaveChangesAsync(token);
            }
            await authorize(token);
            await transaction.CommitAsync(token);
            return result;
        }, token);
}
