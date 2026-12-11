using WhaleDeck.Application.Models;

namespace WhaleDeck.Application.Services;

public sealed partial class TavernTemplateSettingsService
{
    public async Task<TavernTemplateSettings> ImportAsync(TerminalActor actor, string kind, Guid id, long version,
        bool replace, Stream input, CancellationToken token)
    {
        await access.RequireAccessAsync(actor, token);
        if (kind is not ("context" or "instruct" or "sysprompt") || id == Guid.Empty || version is < 0 or long.MaxValue) throw Invalid();
        var saved = await repository.ReadAsync(actor.Subject, token);
        if (saved.Version != version) throw new InvalidOperationException("TAVERN_TEMPLATE_CHANGED");
        if (kind != "context" && saved.Draft.ContextPresets.Any(item => item.Id == id) ||
            kind != "instruct" && saved.Draft.InstructPresets.Any(item => item.Id == id) ||
            kind != "sysprompt" && saved.Draft.SystemPromptPresets.Any(item => item.Id == id)) throw Invalid();
        var exists = kind switch
        {
            "context" => saved.Draft.ContextPresets.Any(item => item.Id == id),
            "instruct" => saved.Draft.InstructPresets.Any(item => item.Id == id),
            _ => saved.Draft.SystemPromptPresets.Any(item => item.Id == id)
        };
        if (exists && !replace) throw new InvalidOperationException("TAVERN_TEMPLATE_CHANGED");
        using var memory = new MemoryStream(); var buffer = new byte[16384]; int count;
        while ((count = await input.ReadAsync(buffer, token)) > 0)
        {
            if (memory.Length + count > TavernTemplatePresetJson.MaximumBytes) throw Limit();
            memory.Write(buffer, 0, count);
        }
        var bytes = memory.ToArray();
        var draft = kind switch
        {
            "context" => saved.Draft with { ContextPresets = Upsert(saved.Draft.ContextPresets,
                TavernTemplatePresetJson.ReadContext(id, bytes, token), item => item.Id == id) },
            "instruct" => saved.Draft with { InstructPresets = Upsert(saved.Draft.InstructPresets,
                TavernTemplatePresetJson.ReadInstruct(id, bytes, token), item => item.Id == id) },
            _ => saved.Draft with { SystemPromptPresets = Upsert(saved.Draft.SystemPromptPresets,
                TavernTemplatePresetJson.ReadSystemPrompt(id, bytes, token), item => item.Id == id) }
        };
        return await SaveAsync(actor, new(version, draft), token);

        static T[] Upsert<T>(T[] items, T imported, Func<T, bool> matches) => items.Any(matches)
            ? items.Select(item => matches(item) ? imported : item).ToArray() : [.. items, imported];
    }
    public async Task<byte[]> ExportAsync(TerminalActor actor, string kind, Guid id, long version, CancellationToken token)
    {
        await access.RequireAccessAsync(actor, token);
        if (kind is not ("context" or "instruct" or "sysprompt") || id == Guid.Empty || version < 0) throw Invalid();
        var saved = await repository.ReadAsync(actor.Subject, token);
        if (saved.Version != version) throw new InvalidOperationException("TAVERN_TEMPLATE_CHANGED");
        var bytes = kind switch
        {
            "context" => TavernTemplatePresetJson.Write(saved.Draft.ContextPresets.SingleOrDefault(item => item.Id == id)
                ?? throw new KeyNotFoundException("TAVERN_TEMPLATE_PRESET_NOT_FOUND"), token),
            "instruct" => TavernTemplatePresetJson.Write(saved.Draft.InstructPresets.SingleOrDefault(item => item.Id == id)
                ?? throw new KeyNotFoundException("TAVERN_TEMPLATE_PRESET_NOT_FOUND"), token),
            _ => TavernTemplatePresetJson.Write(saved.Draft.SystemPromptPresets.SingleOrDefault(item => item.Id == id)
                ?? throw new KeyNotFoundException("TAVERN_TEMPLATE_PRESET_NOT_FOUND"), token)
        };
        await access.RequireAccessAsync(actor, token); return bytes;
    }
}
