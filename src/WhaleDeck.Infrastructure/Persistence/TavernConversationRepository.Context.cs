using System.Data;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using WhaleDeck.Application.Services;

namespace WhaleDeck.Infrastructure.Persistence;

public sealed partial class TavernConversationRepository
{
    public Task<TavernContextSource?> ReadContextAsync(string owner, Guid id, long version, CancellationToken token) =>
        db.Database.CreateExecutionStrategy().ExecuteAsync<TavernContextSource?>(async _ =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, token);
            var conversation = await Conversations(owner).AsNoTracking().SingleOrDefaultAsync(row => row.Id == id, token);
            if (conversation is null) return null;
            CheckVersion(conversation, version);
            var character = await db.TavernCharacters.AsNoTracking()
                .Where(row => row.OwnerSubject == owner && row.Id == conversation.CharacterId && !row.Deleted)
                .Select(row => new TavernContextCharacter(row.Id, row.Version, row.Name, row.Description,
                    row.Personality, row.Scenario, row.ExampleDialogue)).SingleOrDefaultAsync(token)
                ?? throw new KeyNotFoundException("TAVERN_CHARACTER_NOT_FOUND");
            var bytes = Encoding.UTF8.GetByteCount(character.Name) + Encoding.UTF8.GetByteCount(character.Description) +
                Encoding.UTF8.GetByteCount(character.Personality) + Encoding.UTF8.GetByteCount(character.Scenario) +
                Encoding.UTF8.GetByteCount(character.Examples);
            var prompts = (await db.TavernPromptSettings.AsNoTracking().SingleOrDefaultAsync(row => row.OwnerSubject == owner, token))?.View()
                ?? TavernPrompts.Empty;
            bytes = checked(bytes + Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(prompts.Draft)));
            if (bytes > TavernContext.MaximumBytes) throw new ArgumentException("TAVERN_CONTEXT_LIMIT");
            var rows = Messages(owner, id).AsNoTracking().Where(row => !row.Deleted);
            var excluded = await rows.CountAsync(row => row.Excluded, token);
            var included = rows.Where(row => !row.Excluded).OrderBy(row => row.Position).ThenBy(row => row.Id)
                .Select(row => new TavernContextMessage(row.Id, row.Position, row.Speaker, row.Text));
            var messages = new List<TavernContextMessage>();
            await foreach (var message in included.AsAsyncEnumerable().WithCancellation(token))
            {
                bytes = checked(bytes + Encoding.UTF8.GetByteCount(message.Text));
                if (bytes > TavernContext.MaximumBytes || messages.Count >= TavernContext.MaximumMessages)
                    throw new ArgumentException("TAVERN_CONTEXT_LIMIT");
                messages.Add(message);
            }
            await transaction.CommitAsync(token);
            return new(conversation.View(), character, messages.ToArray(), excluded, prompts);
        }, token);
}
