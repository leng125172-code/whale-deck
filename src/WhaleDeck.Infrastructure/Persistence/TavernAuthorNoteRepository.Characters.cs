using System.Data;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using WhaleDeck.Application.Models;
using WhaleDeck.Application.Services;

namespace WhaleDeck.Infrastructure.Persistence;

public sealed partial class TavernAuthorNoteRepository
{
    public Task<TavernCharacterAuthorNoteSettings> ReadCharacterAsync(string owner, Guid character, CancellationToken token) =>
        db.Database.CreateExecutionStrategy().ExecuteAsync<TavernCharacterAuthorNoteSettings>(async _ =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, token);
            var version = await db.TavernCharacters.AsNoTracking().Where(row => row.OwnerSubject == owner && row.Id == character && !row.Deleted)
                .Select(row => (long?)row.Version).SingleOrDefaultAsync(token)
                ?? throw new KeyNotFoundException("TAVERN_CHARACTER_NOT_FOUND");
            var row = await db.TavernCharacterAuthorNotes.AsNoTracking().SingleOrDefaultAsync(row => row.OwnerSubject == owner && row.CharacterId == character, token);
            await transaction.CommitAsync(token);
            return row?.View(version) ?? new(character, version, 0, new(""));
        }, token);

    public Task<TavernCharacterAuthorNoteSettings> SaveCharacterAsync(TerminalActor actor, Guid character,
        SaveTavernCharacterAuthorNote command, DateTimeOffset now, Func<CancellationToken, Task> authorize, CancellationToken token) =>
        db.Database.CreateExecutionStrategy().ExecuteAsync<TavernCharacterAuthorNoteSettings>(async _ =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(token);
            try
            {
                // Follow the established owner -> character lock order used by card/rule writers.
                await TavernRegexSettingsRepository.LockOwnerAsync(db, actor.Subject, token);
                var role = (await db.TavernCharacters.FromSqlInterpolated($"SELECT * FROM tavern_characters WHERE owner_subject={actor.Subject} AND id={character} AND NOT deleted FOR UPDATE")
                    .AsNoTracking().ToArrayAsync(token)).SingleOrDefault() ?? throw new KeyNotFoundException("TAVERN_CHARACTER_NOT_FOUND");
                if (role.Version != command.ExpectedCharacterVersion) throw CharacterChanged();
                var row = await db.TavernCharacterAuthorNotes.SingleOrDefaultAsync(row => row.OwnerSubject == actor.Subject && row.CharacterId == character, token);
                if ((row?.Version ?? 0) != command.ExpectedVersion) throw CharacterChanged();
                if (row is null)
                {
                    row = new() { OwnerSubject = actor.Subject, CharacterId = character };
                    db.TavernCharacterAuthorNotes.Add(row);
                }
                row.Content = command.Draft!.Content; row.Enabled = command.Draft.Enabled; row.Position = command.Draft.Position;
                row.Version = checked(command.ExpectedVersion + 1);
                Audit(actor, "tavern.author-note.character", "tavern-character-author-note", character.ToString("D"), now);
                await db.SaveChangesAsync(token);
                await CheckCharacterBudgetAsync(db, actor.Subject, token);
                await authorize(token);
                await transaction.CommitAsync(token);
                return row.View(role.Version);
            }
            catch (DbUpdateConcurrencyException error) { throw CharacterChanged(error); }
            catch (DbUpdateException error) when (error.InnerException is PostgresException
            { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: "PK_tavern_character_author_notes" })
            { throw CharacterChanged(error); }
            catch (PostgresException error) when (error.SqlState == PostgresErrorCodes.LockNotAvailable)
            { throw new InvalidOperationException("TAVERN_AUTHOR_NOTE_BUSY", error); }
            catch (InvalidOperationException error) when (error.InnerException is PostgresException
            { SqlState: PostgresErrorCodes.LockNotAvailable })
            { throw new InvalidOperationException("TAVERN_AUTHOR_NOTE_BUSY", error); }
        }, token);

    private static async Task CheckCharacterBudgetAsync(PlatformDbContext context, string owner, CancellationToken token)
    {
        var bytes = await context.Database.SqlQuery<long>($"""
            SELECT COALESCE(sum(octet_length(content)),0)::bigint AS "Value"
            FROM tavern_character_author_notes WHERE owner_subject={owner}
            """).SingleAsync(token);
        var configured = await context.TavernCharacterAuthorNotes.CountAsync(row => row.OwnerSubject == owner && (row.Enabled || row.Content != ""), token);
        if (bytes > TavernAuthorNotes.MaximumCharacterNoteBytes || configured > TavernAuthorNotes.MaximumCharacterNotes)
            throw new InvalidOperationException("TAVERN_AUTHOR_NOTE_BUDGET");
    }

    internal static Task ClearCharacterAsync(PlatformDbContext context, string owner, Guid character, CancellationToken token) =>
        context.TavernCharacterAuthorNotes.Where(row => row.OwnerSubject == owner && row.CharacterId == character)
            .ExecuteUpdateAsync(update => update.SetProperty(row => row.Content, "").SetProperty(row => row.Enabled, false)
                .SetProperty(row => row.Position, 0).SetProperty(row => row.Version, row => row.Version + 1), token);

    private static InvalidOperationException CharacterChanged(Exception? inner = null) => new("TAVERN_CHARACTER_AUTHOR_NOTE_CHANGED", inner);
}
