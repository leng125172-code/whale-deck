using System.Data;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using WhaleDeck.Application.Services;

namespace WhaleDeck.Infrastructure.Persistence;

public sealed partial class TavernConversationRepository
{
    public Task<TavernContextSource?> ReadContextAsync(string owner, Guid id, long version, CancellationToken token, TavernPersonaSelection? selection = null) =>
        db.Database.CreateExecutionStrategy().ExecuteAsync<TavernContextSource?>(async _ =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, token);
            var conversation = await Conversations(owner).AsNoTracking().SingleOrDefaultAsync(row => row.Id == id, token);
            if (conversation is null) return null;
            CheckVersion(conversation, version);
            var selected = await db.TavernCharacters.AsNoTracking()
                .Where(row => row.OwnerSubject == owner && row.Id == conversation.CharacterId && !row.Deleted)
                .Select(row => new
                {
                    row.Id,
                    row.Version,
                    row.Name,
                    row.Description,
                    row.Personality,
                    row.Scenario,
                    row.ExampleDialogue,
                    row.SourceCardJson
                }).SingleOrDefaultAsync(token)
                ?? throw new KeyNotFoundException("TAVERN_CHARACTER_NOT_FOUND");
            var metadata = TavernCharacterCard.ReadMetadata(selected.SourceCardJson);
            var character = new TavernContextCharacter(selected.Id, selected.Version, selected.Name, selected.Description,
                selected.Personality, selected.Scenario, selected.ExampleDialogue, metadata?.SystemPrompt, metadata?.PostHistoryInstructions);
            var bytes = Encoding.UTF8.GetByteCount(character.Name) + Encoding.UTF8.GetByteCount(character.Description) +
                Encoding.UTF8.GetByteCount(character.Personality) + Encoding.UTF8.GetByteCount(character.Scenario) +
                Encoding.UTF8.GetByteCount(character.Examples) + Encoding.UTF8.GetByteCount(character.SystemPrompt ?? "") +
                Encoding.UTF8.GetByteCount(character.PostHistoryInstructions ?? "");
            var prompts = (await db.TavernPromptSettings.AsNoTracking().SingleOrDefaultAsync(row => row.OwnerSubject == owner, token))?.View()
                ?? TavernPrompts.Empty;
            var personas = (await db.TavernPersonaSettings.AsNoTracking().SingleOrDefaultAsync(row => row.OwnerSubject == owner, token))?.View()
                ?? TavernPersonas.Empty;
            var persona = TavernPersonaBindings.Resolve(personas, conversation.View(), selection);
            bytes = checked(bytes + Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(prompts.Draft)) +
                Encoding.UTF8.GetByteCount(persona?.Description ?? ""));
            if (bytes > TavernContext.MaximumBytes) throw new ArgumentException("TAVERN_CONTEXT_LIMIT");
            var worldBooks = await TavernWorldBookContextReader.ReadAsync(db, owner, character.Id, id, persona?.Id,
                TavernContext.MaximumBytes - bytes, token);
            bytes = checked(bytes + worldBooks.Bytes);
            var rows = Messages(owner, id).AsNoTracking().Where(row => !row.Deleted);
            var excluded = await rows.CountAsync(row => row.Excluded, token);
            var included = MessageSnapshots(owner, id, includedOnly: true).Take(TavernContext.MaximumMessages + 1);
            var messages = new List<TavernContextMessage>();
            await foreach (var message in included.AsAsyncEnumerable().WithCancellation(token))
            {
                bytes = checked(bytes + Encoding.UTF8.GetByteCount(message.Text));
                if (bytes > TavernContext.MaximumBytes || messages.Count >= TavernContext.MaximumMessages)
                    throw new ArgumentException("TAVERN_CONTEXT_LIMIT");
                var name = TavernChatJsonl.DisplayName(message.Name);
                bytes = checked(bytes + Encoding.UTF8.GetByteCount(name ?? ""));
                if (bytes > TavernContext.MaximumBytes) throw new ArgumentException("TAVERN_CONTEXT_LIMIT");
                messages.Add(new(message.Id, message.Position, message.Speaker, message.Text, name));
            }
            await transaction.CommitAsync(token);
            return new(conversation.View(), character, messages.ToArray(), excluded, prompts, personas, worldBooks.Source);
        }, token);
}
