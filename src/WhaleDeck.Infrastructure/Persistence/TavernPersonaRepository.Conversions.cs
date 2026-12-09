using System.Data;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using WhaleDeck.Application.Models;
using WhaleDeck.Application.Services;

namespace WhaleDeck.Infrastructure.Persistence;

public sealed partial class TavernPersonaRepository
{
    public Task<TavernPersonaConversionSnapshot> ReadConversionAsync(string owner, Guid character, CancellationToken token) =>
        db.Database.CreateExecutionStrategy().ExecuteAsync<TavernPersonaConversionSnapshot>(async _ =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, token);
            var source = await db.TavernCharacters.AsNoTracking().Where(row => row.OwnerSubject == owner && row.Id == character && !row.Deleted)
                .Select(row => new TavernPersonaConversionSource(row.Id, row.Version, row.Name, row.Description, row.CardImage != null))
                .SingleOrDefaultAsync(token) ?? throw new KeyNotFoundException("TAVERN_CHARACTER_NOT_FOUND");
            var settings = (await db.TavernPersonaSettings.AsNoTracking().SingleOrDefaultAsync(row => row.OwnerSubject == owner, token))?.View()
                ?? TavernPersonas.Empty;
            await transaction.CommitAsync(token);
            return new(source, settings);
        }, token);

    public Task<TavernPersonaSettings> ConvertAsync(TerminalActor actor, Guid character, ConvertTavernCharacterPersona command,
        DateTimeOffset now, Func<CancellationToken, Task> authorize, CancellationToken token) =>
        db.Database.CreateExecutionStrategy().ExecuteAsync<TavernPersonaSettings>(async _ =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(token);
            var record = await LockSettingsAsync(actor.Subject, token);
            var settings = record?.View() ?? TavernPersonas.Empty;
            if (settings.Version != command.ExpectedVersion) throw Changed();
            var row = (await db.TavernCharacters.FromSqlInterpolated($"""
                SELECT * FROM tavern_characters WHERE owner_subject = {actor.Subject} AND id = {character} AND NOT deleted FOR SHARE
                """).AsNoTracking().ToArrayAsync(token)).SingleOrDefault() ?? throw new KeyNotFoundException("TAVERN_CHARACTER_NOT_FOUND");
            if (row.Version != command.CharacterVersion) throw new InvalidOperationException("TAVERN_CHARACTER_VERSION_CHANGED");
            var previous = settings.Draft.Personas!.SingleOrDefault(item => item.Id == command.PersonaId);
            if (previous is not null && !command.ReplaceExisting) throw Changed();
            if (command.ReplaceExisting && previous is null) throw new KeyNotFoundException("TAVERN_PERSONA_NOT_FOUND");
            if (previous is not null && previous.Name != row.Name) throw new ArgumentException("TAVERN_PERSONA_INVALID");
            var persona = TavernPersonaConversions.Create(new(row.Id, row.Version, row.Name, row.Description, false), command.PersonaId, command.SwapMacros);
            var draft = settings.Draft with
            {
                Personas = previous is null ? [.. settings.Draft.Personas!, persona]
                : settings.Draft.Personas!.Select(item => item.Id == persona.Id ? persona : item).ToArray()
            };
            TavernPersonas.Validate(draft);
            // The character share lock also stabilizes image replacement through its versioned write.
            var bytes = await db.Set<TavernCharacterImageRecord>().AsNoTracking()
                .Where(image => image.OwnerSubject == actor.Subject && image.CharacterId == character).Select(image => image.Bytes).SingleOrDefaultAsync(token);
            var image = TavernPersonaConversions.CopyAvatar(bytes, token);
            if (record is null)
            {
                record = new() { OwnerSubject = actor.Subject, SettingsJson = "{}" };
                db.TavernPersonaSettings.Add(record);
            }
            record.SettingsJson = JsonSerializer.Serialize(draft);
            record.Version = checked(settings.Version + 1);
            var avatar = await db.TavernPersonaAvatars.SingleOrDefaultAsync(item => item.OwnerSubject == actor.Subject && item.PersonaId == persona.Id, token);
            if (image is null && avatar is not null) db.TavernPersonaAvatars.Remove(avatar);
            if (image is not null)
            {
                if (avatar is null) db.TavernPersonaAvatars.Add(new() { OwnerSubject = actor.Subject, PersonaId = persona.Id, Image = image });
                else avatar.Image = image;
            }
            Audit(actor, "convert", persona.Id.ToString("D"), now);
            await SaveChangesAsync(token);
            var result = await ViewAsync(record, token);
            await authorize(token);
            await transaction.CommitAsync(token);
            return result;
        }, token);
}
