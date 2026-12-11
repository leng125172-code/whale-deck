using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using WhaleDeck.Application.Models;

namespace WhaleDeck.Application.Services;

public interface ITavernTextTokenizer
{
    int Count(string text, TavernTokenizer encoding);
}

public sealed record TavernContextCharacter(Guid Id, long Version, string Name, string Description,
    string Personality, string Scenario, string Examples, string? SystemPrompt = null, string? PostHistoryInstructions = null,
    string? CreatorNotes = null, string? DepthPrompt = null, string? CardVersion = null);
public sealed record TavernContextMessage(Guid Id, long Position, string Speaker, string Text, string? Name = null);
public sealed record TavernContextSource(TavernConversation Conversation, TavernContextCharacter Character,
    TavernContextMessage[] Messages, int ExcludedMessages, TavernPromptSettings? Prompts = null, TavernPersonaSettings? Personas = null,
    TavernWorldBookContextSource? WorldBooks = null, TavernWorldFilterContext? WorldFilters = null,
    TavernWorldTimedSnapshot? TimedWorld = null, TavernRegexSnapshot? Regex = null,
    TavernHistoryMacroSnapshot? HistoryMacros = null, string? ChoiceSeed = null,
    TavernIdleTimeSnapshot? IdleTime = null, TavernAuthorNoteSnapshot? AuthorNote = null,
    TavernTemplateSettings? Templates = null);
public sealed record TavernContextItem(string Kind, string Role, string Content, int TextTokens, Guid? MessageId = null,
    string? Name = null);
public sealed record TavernContextInspection(Guid ConversationId, long ConversationVersion, Guid CharacterId,
    long CharacterVersion, string Tokenizer, int MaximumTextTokens, int TextTokens, bool FitsTextBudget,
    int ExcludedMessages, string SnapshotHash, TavernContextItem[] Items, long PromptVersion = 0, string GenerationMode = "normal",
    long PersonaSettingsVersion = 0, Guid? PersonaId = null, TavernContextWorldBook[]? WorldBooks = null,
    TavernWorldBookContextScope[]? WorldBookScopes = null, bool WorldBooksApplied = false,
    string? MacroProfile = null, int UnresolvedMacroItems = 0, TavernTimeEnvironment? MacroTime = null,
    TavernAuthorNoteInspection? AuthorNote = null, long TemplateVersion = 0);

public sealed class TavernContext(TavernCharacters access, ITavernConversationRepository repository, ITavernTextTokenizer tokenizer,
    TavernTimeOperations times)
{
    public const int MaximumBytes = 16 * 1024 * 1024;
    public const int MaximumMessages = 10000;

    public async Task<TavernContextInspection> InspectAsync(TerminalActor actor, Guid id, long version,
        string? requestedEncoding, int maximumTextTokens, string generationMode, CancellationToken token, TavernPersonaSelection? selection = null,
        TavernTimeRequest? requestedTime = null)
    {
        await access.RequireAccessAsync(actor, token);
        var encoding = requestedEncoding switch
        {
            null or "cl100k_base" => TavernTokenizer.Cl100kBase,
            "o200k_base" => TavernTokenizer.O200kBase,
            _ => throw new ArgumentException("TAVERN_CONTEXT_INVALID")
        };
        if (id == Guid.Empty || version < 1 || maximumTextTokens is < 1 or > 1000000 || !TavernPrompts.IsMode(generationMode))
            throw new ArgumentException("TAVERN_CONTEXT_INVALID");
        var source = await repository.ReadContextAsync(actor.Subject, id, version, token, selection)
            ?? throw new KeyNotFoundException("TAVERN_CHAT_NOT_FOUND");
        var items = new List<TavernContextItem>();
        var compiledBytes = 0;
        var prompts = source.Prompts ?? TavernPrompts.Empty;
        var personas = source.Personas ?? TavernPersonas.Empty;
        var persona = TavernPersonaBindings.Resolve(personas, source.Conversation, selection);
        using var time = times.Capture(requestedTime, token);
        var macros = new TavernIdentityMacros(source, persona, token, time: time);
        var authorNote = TavernAuthorNoteComposition.AfterWorldInfo(source, persona, null, token);
        var unresolvedMacroItems = 0;
        var worldBooks = source.WorldBooks ?? new TavernWorldBookContextSource(
            TavernWorldBookContext.EmptyScopes(source.Character.Id, id, persona?.Id), []);
        var roleMain = prompts.Draft.PreferCharacterMain && !string.IsNullOrEmpty(source.Character.SystemPrompt);
        Add(roleMain ? "character.main-prompt" : "prompt.main", "system",
            TavernPromptOverride.Resolve(roleMain, source.Character.SystemPrompt, prompts.Draft.Main!, TavernPromptOverride.MaximumExpandedBytes, token));
        Add("character.name", "system", source.Character.Name);
        Add("character.description", "system", source.Character.Description);
        Add("character.personality", "system", source.Character.Personality);
        AddAuthorNote(2);
        Add("character.scenario", "system", source.Character.Scenario);
        AddAuthorNote(0);
        if (persona?.Position == "prompt")
            Add("persona.description", "system", persona.Description!, name: persona.Name);
        Add("character.examples", "system", source.Character.Examples);
        Add("prompt.auxiliary", "system", prompts.Draft.Auxiliary!);
        var modules = prompts.Draft.Modules!.Where(module => module.Enabled && module.Triggers!.Contains(generationMode, StringComparer.Ordinal))
            .GroupBy(module => Math.Max(0, source.Messages.Length - module.Depth)).ToDictionary(group => group.Key, group => group.ToArray());
        for (var position = 0; position <= source.Messages.Length; position++)
        {
            if (authorNote.Injection is { Position: 1 } note && position == Math.Max(0, source.Messages.Length -
                (generationMode == "continue" && note.Depth == 0 ? 1 : note.Depth))) AddAuthorNote(1);
            if (persona?.Position == "history" && position == Math.Max(0, source.Messages.Length - persona.Depth))
                Add("persona.description", persona.Role!, persona.Description!, name: persona.Name);
            if (modules.TryGetValue(position, out var insertions))
                foreach (var module in insertions)
                    Add("prompt.module", module.Role!, module.Content!, name: module.Name);
            if (position == source.Messages.Length) break;
            var message = source.Messages[position];
            Add("history", message.Speaker == "user" ? "user" : "assistant", message.Text, message.Id, message.Name);
        }
        var rolePost = prompts.Draft.PreferCharacterPostHistory && !string.IsNullOrEmpty(source.Character.PostHistoryInstructions);
        Add(rolePost ? "character.post-history" : "prompt.post-history", "system",
            TavernPromptOverride.Resolve(rolePost, source.Character.PostHistoryInstructions, prompts.Draft.PostHistory!,
                TavernPromptOverride.MaximumExpandedBytes, token));
        var name = encoding == TavernTokenizer.Cl100kBase ? "cl100k_base" : "o200k_base";
        var total = items.Sum(item => item.TextTokens);
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var value in new[]
        {
            "WhaleDeck.Context.v15", TavernIdentityMacros.Profile, source.ChoiceSeed ?? "", id.ToString("D"), source.Conversation.Version.ToString(CultureInfo.InvariantCulture),
            source.Character.Id.ToString("D"), source.Character.Version.ToString(CultureInfo.InvariantCulture), name,
            prompts.Version.ToString(CultureInfo.InvariantCulture), generationMode,
            personas.Version.ToString(CultureInfo.InvariantCulture), persona?.Id.ToString("D") ?? ""
        }) Hash(value);
        Hash(JsonSerializer.Serialize(source.WorldFilters));
        Hash(JsonSerializer.Serialize(source.Regex));
        Hash(JsonSerializer.Serialize(source.HistoryMacros));
        Hash(JsonSerializer.Serialize(source.IdleTime));
        Hash(JsonSerializer.Serialize(source.AuthorNote));
        Hash(JsonSerializer.Serialize(source.Templates));
        Hash(macros.UsedTimeMacro ? JsonSerializer.Serialize(time.Snapshot) : "");
        Hash(worldBooks.Scopes.Length.ToString(CultureInfo.InvariantCulture));
        foreach (var scope in worldBooks.Scopes)
        {
            Hash(scope.Scope); Hash(scope.TargetId?.ToString("D") ?? ""); Hash(scope.Version.ToString(CultureInfo.InvariantCulture));
            Hash(scope.PrimaryBookId?.ToString("D") ?? "");
            Hash(scope.BookIds.Length.ToString(CultureInfo.InvariantCulture));
            foreach (var bookId in scope.BookIds) Hash(bookId.ToString("D"));
        }
        Hash(worldBooks.Books.Length.ToString(CultureInfo.InvariantCulture));
        foreach (var book in worldBooks.Books)
        {
            Hash(book.Id.ToString("D")); Hash(book.Version.ToString(CultureInfo.InvariantCulture)); Hash(JsonSerializer.Serialize(book.Draft));
        }
        foreach (var item in items)
        {
            Hash(item.Kind); Hash(item.Role); Hash(item.Content); Hash(item.MessageId?.ToString("D") ?? ""); Hash(item.Name ?? "");
        }
        var hash = Convert.ToHexString(digest.GetHashAndReset());
        await access.RequireAccessAsync(actor, token);
        return new(id, source.Conversation.Version, source.Character.Id, source.Character.Version, name,
            maximumTextTokens, total, total <= maximumTextTokens, source.ExcludedMessages, hash, items.ToArray(), prompts.Version, generationMode,
            personas.Version, persona?.Id, TavernWorldBookContext.Describe(worldBooks), worldBooks.Scopes,
            MacroProfile: TavernIdentityMacros.Profile, UnresolvedMacroItems: unresolvedMacroItems,
            MacroTime: macros.UsedTimeMacro ? time.Snapshot : null,
            AuthorNote: TavernAuthorNoteComposition.Describe(source, authorNote), TemplateVersion: source.Templates?.Version ?? 0);

        void AddAuthorNote(int position)
        {
            if (authorNote.Injection is not { } note || note.Position != position) return;
            var text = macros.Expand(TavernWorldKeywordScan.Trim(note.Content));
            // getExtensionPrompt trims raw extension values; chat injection also trims the expanded start.
            if (position == 1) text = TavernWorldPlacement.TrimStart(text);
            Add("author-note", note.Role == 0 ? "system" : note.Role == 1 ? "user" : "assistant", text,
                name: note.Role == 0 ? "" : note.Role == 1 ? persona?.Name ?? "我" : source.Character.Name, expand: false);
        }

        void Add(string kind, string role, string content, Guid? messageId = null, string? name = null, bool expand = true)
        {
            token.ThrowIfCancellationRequested();
            // Saved history is already a user-visible record, not a macro program to execute again.
            if (messageId is null)
            {
                if (expand) content = macros.Expand(content, maximumBytes: kind is "character.main-prompt" or "prompt.main" or
                    "character.post-history" or "prompt.post-history" ? TavernPromptOverride.MaximumExpandedBytes : MaximumBytes);
                if (TavernIdentityMacros.HasUnresolved(content)) unresolvedMacroItems++;
            }
            compiledBytes = checked(compiledBytes + Encoding.UTF8.GetByteCount(content));
            if (compiledBytes > MaximumBytes) throw new ArgumentException("TAVERN_CONTEXT_LIMIT");
            if (content.Length == 0 && messageId is null) return;
            items.Add(new(kind, role, content, tokenizer.Count(content, encoding), messageId, name));
        }

        void Hash(string value)
        {
            var bytes = Encoding.UTF8.GetBytes(value);
            Span<byte> size = stackalloc byte[4];
            BinaryPrimitives.WriteInt32LittleEndian(size, bytes.Length);
            digest.AppendData(size);
            digest.AppendData(bytes);
        }
    }
}
