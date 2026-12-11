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
            var source = await ReadContextCoreAsync(owner, id, version, selection, token);
            await transaction.CommitAsync(token);
            return source;
        }, token);

    internal async Task<TavernContextSource?> ReadContextCoreAsync(string owner, Guid id, long version,
        TavernPersonaSelection? selection, CancellationToken token)
    {
        // Avoid transferring an oversized archive header before parsing any macro/configuration fields.
        var headerBytes = await db.Database.SqlQuery<int>($"""
            SELECT COALESCE(octet_length(header_json::text),0) AS "Value"
            FROM tavern_conversations WHERE owner_subject={owner} AND id={id} AND NOT deleted
            """).SingleOrDefaultAsync(token);
        if (headerBytes > TavernContext.MaximumBytes) throw new ArgumentException("TAVERN_CONTEXT_LIMIT");
        var conversation = await Conversations(owner).AsNoTracking().SingleOrDefaultAsync(row => row.Id == id, token);
        if (conversation is null) return null;
        CheckVersion(conversation, version);
        var choiceSeed = TavernChoiceMacros.ResolveSeed(conversation.MacroOriginId, conversation.HeaderJson, token);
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
                row.LibraryTags,
                row.SourceCardJson
            }).SingleOrDefaultAsync(token)
            ?? throw new KeyNotFoundException("TAVERN_CHARACTER_NOT_FOUND");
        var metadata = TavernCharacterCard.ReadMetadata(selected.SourceCardJson);
        var character = new TavernContextCharacter(selected.Id, selected.Version, selected.Name, selected.Description,
            selected.Personality, selected.Scenario, selected.ExampleDialogue, metadata?.SystemPrompt, metadata?.PostHistoryInstructions,
            metadata?.CreatorNotes, DepthPrompt(selected.SourceCardJson), metadata?.CharacterVersion);
        var bytes = Encoding.UTF8.GetByteCount(choiceSeed) + Encoding.UTF8.GetByteCount(character.Name) + Encoding.UTF8.GetByteCount(character.Description) +
            Encoding.UTF8.GetByteCount(character.Personality) + Encoding.UTF8.GetByteCount(character.Scenario) +
            Encoding.UTF8.GetByteCount(character.Examples) + Encoding.UTF8.GetByteCount(character.SystemPrompt ?? "") +
            Encoding.UTF8.GetByteCount(character.PostHistoryInstructions ?? "") + Encoding.UTF8.GetByteCount(character.CreatorNotes ?? "") +
            Encoding.UTF8.GetByteCount(character.DepthPrompt ?? "") + Encoding.UTF8.GetByteCount(character.CardVersion ?? "") +
            selected.LibraryTags.Sum(Encoding.UTF8.GetByteCount);
        var prompts = (await db.TavernPromptSettings.AsNoTracking().SingleOrDefaultAsync(row => row.OwnerSubject == owner, token))?.View()
            ?? TavernPrompts.Empty;
        var personas = (await db.TavernPersonaSettings.AsNoTracking().SingleOrDefaultAsync(row => row.OwnerSubject == owner, token))?.View()
            ?? TavernPersonas.Empty;
        var persona = TavernPersonaBindings.Resolve(personas, conversation.View(), selection);
        var noteSettings = await TavernAuthorNoteRepository.DefaultsAsync(db, owner, token);
        var templates = await TavernTemplateRepository.ReadAsync(db, owner, token);
        var noteDraft = TavernAuthorNoteMetadata.Read(conversation.HeaderJson, token: token);
        var userMessages = await Messages(owner, id).AsNoTracking().CountAsync(row => !row.Deleted && row.Speaker == "user", token);
        if (userMessages > TavernContext.MaximumMessages) throw new ArgumentException("TAVERN_CONTEXT_LIMIT");
        var characterNote = await db.TavernCharacterAuthorNotes.AsNoTracking()
            .SingleOrDefaultAsync(row => row.OwnerSubject == owner && row.CharacterId == character.Id, token);
        var authorNote = new TavernAuthorNoteSnapshot(noteSettings.Version, noteDraft, noteSettings.AllowWorldScan, userMessages,
            characterNote?.Draft(), characterNote?.Version ?? 0);
        var regexRows = await db.TavernRegexSettings.AsNoTracking().Where(row => row.OwnerSubject == owner &&
            (row.TargetId == Guid.Empty || row.TargetId == character.Id)).ToArrayAsync(token);
        var regex = new TavernRegexSnapshot(regexRows.SingleOrDefault(row => row.TargetId == Guid.Empty)?.View() ?? TavernRegexSettingsService.Empty(Guid.Empty),
            regexRows.SingleOrDefault(row => row.TargetId == character.Id)?.View() ?? TavernRegexSettingsService.FromCard(character.Id, selected.SourceCardJson));
        bytes = checked(bytes + Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(prompts.Draft)) +
            Encoding.UTF8.GetByteCount(persona?.Description ?? "") + JsonSerializer.SerializeToUtf8Bytes(regex).Length +
            JsonSerializer.SerializeToUtf8Bytes(authorNote).Length + JsonSerializer.SerializeToUtf8Bytes(templates).Length);
        if (bytes > TavernContext.MaximumBytes) throw new ArgumentException("TAVERN_CONTEXT_LIMIT");
        var worldBooks = await TavernWorldBookContextReader.ReadAsync(db, owner, character.Id, id, persona?.Id,
            TavernContext.MaximumBytes - bytes, token);
        bytes = checked(bytes + worldBooks.Bytes);
        var filters = await TavernWorldFilterContextReader.ReadAsync(db, owner, worldBooks.Source, selected.LibraryTags, token);
        bytes = checked(bytes + JsonSerializer.SerializeToUtf8Bytes(filters).Length);
        if (bytes > TavernContext.MaximumBytes) throw new ArgumentException("TAVERN_CONTEXT_LIMIT");
        var rows = Messages(owner, id).AsNoTracking().Where(row => !row.Deleted);
        var excluded = await rows.CountAsync(row => row.Excluded, token);
        var included = HistoryMacroRows(owner, id).Take(TavernContext.MaximumMessages + 1);
        var messages = new List<TavernContextMessage>();
        var history = new List<TavernHistoryMacroMessage>();
        Guid? previousUser = null, idleUser = null;
        await foreach (var message in included.AsAsyncEnumerable().WithCancellation(token))
        {
            bytes = checked(bytes + Encoding.UTF8.GetByteCount(message.Text));
            if (bytes > TavernContext.MaximumBytes || history.Count >= TavernContext.MaximumMessages)
                throw new ArgumentException("TAVERN_CONTEXT_LIMIT");
            var name = TavernChatJsonl.DisplayName(message.Name);
            bytes = checked(bytes + Encoding.UTF8.GetByteCount(name ?? ""));
            if (bytes > TavernContext.MaximumBytes) throw new ArgumentException("TAVERN_CONTEXT_LIMIT");
            history.Add(new(message.Speaker, message.Text, message.IsSystem, message.SwipeCount,
                message.SwipeIndex, message.SwipeNull, message.SwipeUnsupported));
            // The reference skips the final non-system message, then selects the
            // preceding user. Excluded rows and in-progress swipes still count.
            if (!message.IsSystem)
            {
                idleUser = previousUser;
                if (message.Speaker == "user") previousUser = message.Id;
            }
            if (!message.Excluded) messages.Add(new(message.Id, message.Position, message.Speaker, message.Text, name));
        }
        var idleTime = await ReadIdleTimeAsync(owner, id, idleUser, TavernContext.MaximumBytes - bytes, token);
        var timed = (await db.TavernWorldTimedStates.AsNoTracking().SingleOrDefaultAsync(row => row.OwnerSubject == owner && row.ConversationId == id, token))?.View(token)
            ?? TavernWorldTimedSnapshot.Empty;
        return new(conversation.View(), character, messages.ToArray(), excluded, prompts, personas, worldBooks.Source, filters, timed, regex,
            TavernHistoryMacros.Read(history, token), choiceSeed, idleTime, authorNote, templates);
    }

    private static string? DepthPrompt(string? source)
    {
        if (source is null) return null;
        using var document = JsonDocument.Parse(source);
        var card = document.RootElement;
        var data = card.TryGetProperty("spec", out _) ? card.GetProperty("data") : card;
        return data.TryGetProperty("extensions", out var extensions) && extensions.ValueKind == JsonValueKind.Object &&
            extensions.TryGetProperty("depth_prompt", out var depth) && depth.ValueKind == JsonValueKind.Object &&
            depth.TryGetProperty("prompt", out var prompt) && prompt.ValueKind == JsonValueKind.String ? prompt.GetString() : null;
    }
}
