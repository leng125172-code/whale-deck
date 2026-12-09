using WhaleDeck.Application.Models;

namespace WhaleDeck.Application.Services;

public sealed record TavernWorldScanDraft(int Depth = 2, bool IncludeNames = true,
    bool CaseSensitive = false, bool WholeWords = false, string InsertionStrategy = "character-first",
    bool Recursive = false, int MaximumSteps = 0, int MinimumActivations = 0, int MinimumDepthMaximum = 0,
    double BudgetPercent = 25, int BudgetCap = 0, bool UseGroupScoring = false, bool NotifyOnOverflow = false);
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
        if (command.ExpectedVersion < 0) throw new ArgumentException("TAVERN_WORLD_SCAN_INVALID");
        Validate(command.Draft);
        var result = await repository.SaveAsync(actor, command, time.GetUtcNow(), current => access.RequireAccessAsync(actor, current), token);
        await access.RequireAccessAsync(actor, token);
        return result;
    }

    public static void Validate(TavernWorldScanDraft? draft)
    {
        if (draft is not
            {
                Depth: >= 0 and <= 1000, MaximumSteps: >= 0 and <= 1000,
                MinimumActivations: >= 0 and <= 8192, MinimumDepthMaximum: >= 0 and <= 1000,
                BudgetCap: >= 0 and <= 1000000
            } || !TavernWorldSourceOrder.IsStrategy(draft.InsertionStrategy) ||
            !double.IsFinite(draft.BudgetPercent) || draft.BudgetPercent is < 0 or > 100 ||
            draft.MaximumSteps > 0 && draft.MinimumActivations > 0)
            throw new ArgumentException("TAVERN_WORLD_SCAN_INVALID");
    }
}
