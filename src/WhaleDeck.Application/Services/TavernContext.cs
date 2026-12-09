using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using WhaleDeck.Application.Models;

namespace WhaleDeck.Application.Services;

public interface ITavernTextTokenizer
{
    int Count(string text, TavernTokenizer encoding);
}

public sealed record TavernContextCharacter(Guid Id, long Version, string Name, string Description,
    string Personality, string Scenario, string Examples);
public sealed record TavernContextMessage(Guid Id, long Position, string Speaker, string Text);
public sealed record TavernContextSource(TavernConversation Conversation, TavernContextCharacter Character,
    TavernContextMessage[] Messages, int ExcludedMessages);
public sealed record TavernContextItem(string Kind, string Role, string Content, int TextTokens, Guid? MessageId = null);
public sealed record TavernContextInspection(Guid ConversationId, long ConversationVersion, Guid CharacterId,
    long CharacterVersion, string Tokenizer, int MaximumTextTokens, int TextTokens, bool FitsTextBudget,
    int ExcludedMessages, string SnapshotHash, TavernContextItem[] Items);

public sealed class TavernContext(TavernCharacters access, ITavernConversationRepository repository, ITavernTextTokenizer tokenizer)
{
    public const int MaximumBytes = 16 * 1024 * 1024;
    public const int MaximumMessages = 10000;

    public async Task<TavernContextInspection> InspectAsync(TerminalActor actor, Guid id, long version,
        string? requestedEncoding, int maximumTextTokens, CancellationToken token)
    {
        await access.RequireAccessAsync(actor, token);
        var encoding = requestedEncoding switch
        {
            null or "cl100k_base" => TavernTokenizer.Cl100kBase,
            "o200k_base" => TavernTokenizer.O200kBase,
            _ => throw new ArgumentException("TAVERN_CONTEXT_INVALID")
        };
        if (id == Guid.Empty || version < 1 || maximumTextTokens is < 1 or > 1000000)
            throw new ArgumentException("TAVERN_CONTEXT_INVALID");
        var source = await repository.ReadContextAsync(actor.Subject, id, version, token)
            ?? throw new KeyNotFoundException("TAVERN_CHAT_NOT_FOUND");
        var items = new List<TavernContextItem>();
        Add("character.name", "system", source.Character.Name);
        Add("character.description", "system", source.Character.Description);
        Add("character.personality", "system", source.Character.Personality);
        Add("character.scenario", "system", source.Character.Scenario);
        Add("character.examples", "system", source.Character.Examples);
        foreach (var message in source.Messages)
            Add("history", message.Speaker == "user" ? "user" : "assistant", message.Text, message.Id);
        var name = encoding == TavernTokenizer.Cl100kBase ? "cl100k_base" : "o200k_base";
        var total = items.Sum(item => item.TextTokens);
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var value in new[]
        {
            "WhaleDeck.Context.v1", id.ToString("D"), source.Conversation.Version.ToString(CultureInfo.InvariantCulture),
            source.Character.Id.ToString("D"), source.Character.Version.ToString(CultureInfo.InvariantCulture), name
        }) Hash(value);
        foreach (var item in items)
        {
            Hash(item.Kind); Hash(item.Role); Hash(item.Content); Hash(item.MessageId?.ToString("D") ?? "");
        }
        var hash = Convert.ToHexString(digest.GetHashAndReset());
        await access.RequireAccessAsync(actor, token);
        return new(id, source.Conversation.Version, source.Character.Id, source.Character.Version, name,
            maximumTextTokens, total, total <= maximumTextTokens, source.ExcludedMessages, hash, items.ToArray());

        void Add(string kind, string role, string content, Guid? messageId = null)
        {
            token.ThrowIfCancellationRequested();
            if (content.Length == 0 && messageId is null) return;
            items.Add(new(kind, role, content, tokenizer.Count(content, encoding), messageId));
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
