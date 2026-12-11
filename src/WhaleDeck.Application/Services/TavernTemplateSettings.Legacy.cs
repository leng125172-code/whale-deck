using System.Text.Json;
using WhaleDeck.Application.Models;

namespace WhaleDeck.Application.Services;

public sealed record MigrateTavernInstructSystemPrompt(long ExpectedVersion, Guid Id, string Name);

public sealed partial class TavernTemplateSettingsService
{
    public async Task<TavernTemplateSettings> MigrateSystemPromptAsync(TerminalActor actor, Guid instructId,
        MigrateTavernInstructSystemPrompt command, CancellationToken token)
    {
        await access.RequireAccessAsync(actor, token);
        if (instructId == Guid.Empty || command.Id == Guid.Empty || command.ExpectedVersion is < 0 or long.MaxValue)
            throw Invalid();
        var saved = await repository.ReadAsync(actor.Subject, token);
        if (saved.Version != command.ExpectedVersion) throw new InvalidOperationException("TAVERN_TEMPLATE_CHANGED");
        var source = saved.Draft.InstructPresets.SingleOrDefault(item => item.Id == instructId)
            ?? throw new KeyNotFoundException("TAVERN_TEMPLATE_PRESET_NOT_FOUND");
        var imported = ExtractLegacySystemPrompt(source, command.Id, command.Name, token);
        if (saved.Draft.ContextPresets.Any(item => item.Id == command.Id) ||
            saved.Draft.InstructPresets.Any(item => item.Id == command.Id) ||
            saved.Draft.SystemPromptPresets.Any(item => item.Id == command.Id))
            throw new InvalidOperationException("TAVERN_TEMPLATE_CHANGED");
        // Preserve the source and active templates. Loading a migrated preset remains an explicit operation.
        return await SaveAsync(actor, new(saved.Version, saved.Draft with
        {
            SystemPromptPresets = [.. saved.Draft.SystemPromptPresets, imported]
        }), token);
    }

    public static TavernSystemPromptPreset ExtractLegacySystemPrompt(TavernInstructPreset preset, Guid id,
        string name, CancellationToken token = default)
    {
        TavernTemplatePresetJson.ValidateSource(preset.Source, token);
        if (preset.Source is null) throw Invalid();
        using var document = JsonDocument.Parse(preset.Source, new() { MaxDepth = 32 });
        if (!document.RootElement.TryGetProperty("system_prompt", out var prompt) ||
            prompt.ValueKind != JsonValueKind.String || prompt.GetString() is not { Length: > 0 } content)
            throw Invalid();
        var result = new TavernSystemPromptPreset(id, name, new() { Content = content },
            JsonSerializer.Serialize(new { name, content }));
        Validate(new() { SystemPromptPresets = [result] }, token);
        return result;
    }
}
