using WhaleDeck.Application.Models;

namespace WhaleDeck.Application.Services;

public sealed record TavernWorldBookBinding(string Scope, Guid TargetId, long Version, long TargetVersion,
    Guid[] BookIds, TavernWorldBookSummary[] AvailableBooks, Guid? PrimaryBookId = null);
public sealed record SaveTavernWorldBookBinding(long ExpectedVersion, long TargetVersion, Guid[]? BookIds, Guid? PrimaryBookId = null);

public interface ITavernWorldBookBindingRepository
{
    Task<TavernWorldBookBinding> ReadAsync(string owner, string scope, Guid target, CancellationToken token);
    Task<TavernWorldBookBinding> SaveAsync(TerminalActor actor, string scope, Guid target,
        SaveTavernWorldBookBinding command, DateTimeOffset now, Func<CancellationToken, Task> authorize, CancellationToken token);
}

public sealed class TavernWorldBookBindings(TavernCharacters access, ITavernWorldBookBindingRepository repository, TimeProvider time)
{
    public async Task<TavernWorldBookBinding> ReadAsync(TerminalActor actor, string scope, Guid target, CancellationToken token)
    {
        ValidateTarget(scope, target);
        await access.RequireAccessAsync(actor, token);
        var result = await repository.ReadAsync(actor.Subject, scope, target, token);
        await access.RequireAccessAsync(actor, token);
        return result;
    }

    public async Task<TavernWorldBookBinding> SaveAsync(TerminalActor actor, string scope, Guid target,
        SaveTavernWorldBookBinding command, CancellationToken token)
    {
        ValidateTarget(scope, target);
        await access.RequireAccessAsync(actor, token);
        if (command.ExpectedVersion < 0 || command.TargetVersion < 0 ||
            command.BookIds is not { } ids || ids.Length > (scope is "persona" or "chat" ? 1 : TavernWorldBooks.MaximumBooks) ||
            ids.Any(id => id == Guid.Empty) || ids.Distinct().Count() != ids.Length) throw Invalid();
        if (command.PrimaryBookId is { } primary && (scope != "character" || !ids.Contains(primary))) throw Invalid();
        var result = await repository.SaveAsync(actor, scope, target, command, time.GetUtcNow(),
            current => access.RequireAccessAsync(actor, current), token);
        await access.RequireAccessAsync(actor, token);
        return result;
    }

    private static void ValidateTarget(string scope, Guid target)
    {
        if (scope is not ("global" or "character" or "persona" or "chat") || (scope == "global") != (target == Guid.Empty)) throw Invalid();
    }
    private static ArgumentException Invalid() => new("TAVERN_WORLDBOOK_BINDING_INVALID");
}
