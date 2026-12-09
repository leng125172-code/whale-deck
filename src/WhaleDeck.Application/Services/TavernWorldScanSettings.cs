using WhaleDeck.Application.Models;

namespace WhaleDeck.Application.Services;

public sealed record TavernWorldScanDraft(int Depth = 2, bool IncludeNames = true,
    bool CaseSensitive = false, bool WholeWords = false, string InsertionStrategy = "character-first");
public sealed record TavernWorldScanSettings(long Version, TavernWorldScanDraft Draft);
public sealed record SaveTavernWorldScanSettings(long ExpectedVersion, TavernWorldScanDraft? Draft);

public interface ITavernWorldScanSettingsRepository
{
    Task<TavernWorldScanSettings> ReadAsync(string owner, CancellationToken token);
    Task<TavernWorldScanSettings> SaveAsync(TerminalActor actor, SaveTavernWorldScanSettings command,
        DateTimeOffset now, Func<CancellationToken, Task> authorize, CancellationToken token);
}

public sealed class TavernWorldScanSettingsService(TavernCharacters access, ITavernWorldScanSettingsRepository repository, TimeProvider time)
{
    public static TavernWorldScanSettings Empty => new(0, new());

    public async Task<TavernWorldScanSettings> ReadAsync(TerminalActor actor, CancellationToken token)
    {
        await access.RequireAccessAsync(actor, token);
        var result = await repository.ReadAsync(actor.Subject, token);
        await access.RequireAccessAsync(actor, token);
        return result;
    }

    public async Task<TavernWorldScanSettings> SaveAsync(TerminalActor actor, SaveTavernWorldScanSettings command, CancellationToken token)
    {
        await access.RequireAccessAsync(actor, token);
        if (command.ExpectedVersion < 0 || command.Draft is not { Depth: >= 0 and <= 1000 } ||
            !TavernWorldSourceOrder.IsStrategy(command.Draft.InsertionStrategy))
            throw new ArgumentException("TAVERN_WORLD_SCAN_INVALID");
        var result = await repository.SaveAsync(actor, command, time.GetUtcNow(), current => access.RequireAccessAsync(actor, current), token);
        await access.RequireAccessAsync(actor, token);
        return result;
    }
}
