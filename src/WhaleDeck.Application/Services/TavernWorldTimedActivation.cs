using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using WhaleDeck.Application.Models;

namespace WhaleDeck.Application.Services;

public sealed record TavernWorldTimedPreparation(string ContextFingerprint, long TimedVersion,
    TavernWorldActivationResult Activation, TavernWorldTimedState NextState, bool DryRun = false);
public sealed record TavernWorldTimedCommit(long Version, TavernWorldActivationResult Activation);

public interface ITavernWorldTimedRepository
{
    Task<TavernWorldTimedCommit> CommitAsync(TerminalActor actor, Guid conversation, long conversationVersion,
        TavernWorldTimedPreparation prepared, TavernPersonaSelection? persona, DateTimeOffset now,
        Func<CancellationToken, Task> authorize, CancellationToken token);
}

// Internal generation-stage service. No endpoint accepts client-provided timed facts or prepared states.
public sealed class TavernWorldTimedActivation(TavernCharacters access, ITavernConversationRepository conversations,
    ITavernWorldTimedRepository repository, ITavernWorldKeywordRuntimeFactory runtimes, ITavernTextTokenizer tokenizer,
    TimeProvider clock)
{
    public async Task<TavernWorldTimedCommit> PrepareAsync(TerminalActor actor, Guid id, long version,
        int maximumContextTokens, TavernTokenizer encoding, string generationMode, CancellationToken token,
        TavernPersonaSelection? persona = null)
    {
        await access.RequireAccessAsync(actor, token);
        if (id == Guid.Empty || version < 1) throw new ArgumentException("TAVERN_WORLD_TIMED_INVALID");
        var source = await conversations.ReadContextAsync(actor.Subject, id, version, token, persona)
            ?? throw new KeyNotFoundException("TAVERN_CHAT_NOT_FOUND");
        using var runtime = runtimes.Create(token);
        var prepared = TavernWorldActivation.EvaluateTimedConfigured(source, persona, maximumContextTokens, encoding,
            runtime, tokenizer, token, generationMode: generationMode);
        return await repository.CommitAsync(actor, id, version, prepared, persona, clock.GetUtcNow(),
            current => access.RequireAccessAsync(actor, current), token);
    }

    public static string Fingerprint(TavernContextSource source, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var bytes = JsonSerializer.SerializeToUtf8Bytes(source);
        if (bytes.Length > TavernContext.MaximumBytes + TavernWorldTimedEffects.MaximumStateBytes)
            throw new InvalidOperationException("TAVERN_WORLD_TIMED_LIMIT");
        token.ThrowIfCancellationRequested();
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(Encoding.UTF8.GetBytes("WhaleDeck.WorldTimedContext.v4\n" + TavernIdentityMacros.Profile + "\n"));
        hash.AppendData(bytes);
        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }
}
