using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using WhaleDeck.Application.Models;
using WhaleDeck.Application.Services;

namespace WhaleDeck.Infrastructure.Persistence;

public sealed partial class TavernPersonaRepository
{
    private async Task<TavernPersonaWorldBookBinding[]> ReadWorldBookBindingsAsync(string owner,
        TavernPersonaDraft draft, CancellationToken token)
    {
        var ids = draft.Personas!.Select(item => item.Id).ToArray();
        var rows = await db.TavernWorldBookBindings.AsNoTracking().Where(row =>
            row.OwnerSubject == owner && row.Scope == "persona" && ids.Contains(row.TargetId)).ToArrayAsync(token);
        return ids.Select(id =>
        {
            var row = rows.SingleOrDefault(item => item.TargetId == id);
            return new TavernPersonaWorldBookBinding(id, row?.Version ?? 0, row?.Ids().SingleOrDefault() is { } book && book != Guid.Empty ? book : null);
        }).ToArray();
    }

    private async Task RestoreWorldBooksAsync(string owner, TavernPersonaDraft previous,
        TavernPersonaWorldBookReference[] references, TavernPersonaWorldBookBinding[] expected, CancellationToken token)
    {
        // The owner book-budget lock precedes the Persona-settings lock, just as ordinary binding writes do.
        // Compare every current identity, including explicit empty connections, before replacing any binding.
        var current = await ReadWorldBookBindingsAsync(owner, previous, token);
        if (current.Length != expected.Length || current.Any(item => !expected.Contains(item))) throw Changed();
        var requested = references.Where(item => item.BookId.HasValue).Select(item => item.BookId!.Value).Distinct().ToArray();
        var available = (await db.TavernWorldBooks.AsNoTracking().Where(row =>
            row.OwnerSubject == owner && !row.Deleted && requested.Contains(row.Id)).Select(row => row.Id).ToArrayAsync(token)).ToHashSet();
        var targets = references.Select(item => item.PersonaId).ToArray();
        var rows = await db.TavernWorldBookBindings.Where(row =>
            row.OwnerSubject == owner && row.Scope == "persona" && targets.Contains(row.TargetId)).ToArrayAsync(token);
        foreach (var reference in references)
        {
            var ids = reference.BookId is { } book && available.Contains(book) ? new[] { book } : [];
            var row = rows.SingleOrDefault(item => item.TargetId == reference.PersonaId);
            if (row is null && ids.Length == 0) continue;
            if (row is not null && row.Ids().SequenceEqual(ids)) continue;
            if (row is null)
            {
                row = new() { OwnerSubject = owner, Scope = "persona", TargetId = reference.PersonaId };
                db.TavernWorldBookBindings.Add(row);
            }
            row.BookIds = JsonSerializer.Serialize(ids);
            row.PrimaryBookId = null;
            row.Version = checked(row.Version + 1);
        }
    }

    public Task<TavernPersonaSettings> ExportAsync(TerminalActor actor, DateTimeOffset now,
        Func<CancellationToken, Task> authorize, CancellationToken token) =>
        db.Database.CreateExecutionStrategy().ExecuteAsync<TavernPersonaSettings>(async _ =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(token);
            await TavernWorldBookRepository.LockBudgetAsync(db, actor.Subject, token);
            var rows = await db.TavernPersonaSettings.FromSqlInterpolated($"""
                SELECT * FROM tavern_persona_settings WHERE owner_subject = {actor.Subject} FOR SHARE
                """).AsNoTracking().ToArrayAsync(token);
            var result = rows.SingleOrDefault() is { } record ? await ViewAsync(record, token)
                : TavernPersonas.Empty with { WorldBookBindings = [] };
            Audit(actor, "backup", "settings", now);
            await SaveChangesAsync(token);
            await authorize(token);
            await transaction.CommitAsync(token);
            return result;
        }, token);
}
