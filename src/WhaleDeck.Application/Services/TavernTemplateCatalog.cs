using WhaleDeck.Application.Models;

namespace WhaleDeck.Application.Services;

public sealed record TavernTemplateCatalogEntry(Guid Id, string Kind, string Name, string Path, string Sha256);
public sealed record TavernTemplateCatalog(string Revision, TavernTemplateCatalogEntry[] Entries);
public interface ITavernTemplateCatalog
{
    TavernTemplateCatalog Read(CancellationToken token);
    byte[] Open(Guid id, CancellationToken token);
}

public sealed class TavernTemplateCatalogService(TavernCharacters access, ITavernTemplateCatalog catalog,
    TavernTemplateSettingsService settings)
{
    public async Task<TavernTemplateCatalog> ReadAsync(TerminalActor actor, CancellationToken token)
    {
        await access.RequireAccessAsync(actor, token);
        var result = catalog.Read(token);
        await access.RequireAccessAsync(actor, token);
        return result;
    }

    public async Task<TavernTemplateSettings> ImportAsync(TerminalActor actor, Guid id, long version,
        bool replace, CancellationToken token)
    {
        await access.RequireAccessAsync(actor, token);
        var entry = catalog.Read(token).Entries.SingleOrDefault(item => item.Id == id)
            ?? throw new KeyNotFoundException("TAVERN_TEMPLATE_PRESET_NOT_FOUND");
        await using var stream = new MemoryStream(catalog.Open(id, token), false);
        return await settings.ImportAsync(actor, entry.Kind, entry.Id, version, replace, stream, token);
    }
}
