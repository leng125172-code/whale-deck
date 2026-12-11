using System.Diagnostics;
using System.Text;
using System.Text.Json;
using WhaleDeck.Application.Models;

namespace WhaleDeck.Application.Services;

public sealed record TavernContextTemplate
{
    public string StoryString { get; init; } = TavernStoryTemplate.DefaultTemplate;
    public string ChatStart { get; init; } = "***";
    public string ExampleSeparator { get; init; } = "***";
    public bool UseStopStrings { get; init; } = true;
    public bool NamesAsStopStrings { get; init; } = true;
    public int StoryStringPosition { get; init; }
    public string StoryStringRole { get; init; } = "system";
    public int StoryStringDepth { get; init; } = 1;
}
public sealed record TavernContextPreset(Guid Id, string Name, TavernContextTemplate Definition, string? Source = null);
public sealed record TavernInstructPreset(Guid Id, string Name, TavernInstructSettings Definition, string? Source = null);
public sealed record TavernSystemPromptTemplate
{
    public string Content { get; init; } = "";
    public string PostHistory { get; init; } = "";
}
public sealed record TavernSystemPromptPreset(Guid Id, string Name, TavernSystemPromptTemplate Definition, string? Source = null);
public sealed record TavernTemplateDraft
{
    public TavernContextTemplate Context { get; init; } = new();
    public TavernInstructSettings Instruct { get; init; } = new() { InputSequence = "### Instruction:", OutputSequence = "### Response:" };
    public TavernContextPreset[] ContextPresets { get; init; } = [];
    public TavernInstructPreset[] InstructPresets { get; init; } = [];
    public TavernSystemPromptTemplate SystemPrompt { get; init; } = new();
    public bool SystemPromptEnabled { get; init; }
    public TavernSystemPromptPreset[] SystemPromptPresets { get; init; } = [];
    public Guid? ContextPresetId { get; init; }
    public Guid? InstructPresetId { get; init; }
    public Guid? SystemPromptPresetId { get; init; }
}
public sealed record TavernTemplateSettings(long Version, TavernTemplateDraft Draft);
public sealed record SaveTavernTemplateSettings(long ExpectedVersion, TavernTemplateDraft? Draft);

public interface ITavernTemplateRepository
{
    Task<TavernTemplateSettings> ReadAsync(string owner, CancellationToken token);
    Task<TavernTemplateSettings> SaveAsync(TerminalActor actor, SaveTavernTemplateSettings command,
        DateTimeOffset now, Func<CancellationToken, Task> authorize, CancellationToken token);
}

public sealed partial class TavernTemplateSettingsService(TavernCharacters access, ITavernTemplateRepository repository,
    ITavernStorySyntaxParser parser, TimeProvider time)
{
    public const int MaximumBytes = 1024 * 1024;
    public const int MaximumStoredBytes = 2 * MaximumBytes;
    public const int MaximumPresets = 64;
    public static TavernTemplateSettings Empty => new(0, new());

    public async Task<TavernTemplateSettings> ReadAsync(TerminalActor actor, CancellationToken token)
    {
        await access.RequireAccessAsync(actor, token);
        var result = await repository.ReadAsync(actor.Subject, token);
        await access.RequireAccessAsync(actor, token);
        return result;
    }
    public async Task<TavernTemplateSettings> SaveAsync(TerminalActor actor, SaveTavernTemplateSettings command, CancellationToken token)
    {
        await access.RequireAccessAsync(actor, token);
        if (command.ExpectedVersion is < 0 or long.MaxValue || command.Draft is null ||
            command.Draft.ContextPresets is not { Length: <= MaximumPresets } ||
            command.Draft.InstructPresets is not { Length: <= MaximumPresets } ||
            command.Draft.SystemPromptPresets is not { Length: <= MaximumPresets }) throw Invalid();
        // Freeze caller-owned arrays before validation and the asynchronous transaction.
        var frozen = command.Draft with { ContextPresets = command.Draft.ContextPresets?.ToArray()!,
            InstructPresets = command.Draft.InstructPresets?.ToArray()!, SystemPromptPresets = command.Draft.SystemPromptPresets?.ToArray()! };
        Validate(frozen, token);
        var started = Stopwatch.GetTimestamp();
        var templates = new HashSet<string>(StringComparer.Ordinal) { frozen.Context.StoryString };
        foreach (var preset in frozen.ContextPresets) templates.Add(preset.Definition.StoryString);
        foreach (var source in templates)
        {
            token.ThrowIfCancellationRequested();
            if (Stopwatch.GetElapsedTime(started) > TimeSpan.FromSeconds(2)) throw Limit();
            using var syntax = parser.Parse(source, token);
            if (Stopwatch.GetElapsedTime(started) > TimeSpan.FromSeconds(2)) throw Limit();
        }
        var result = await repository.SaveAsync(actor, command with { Draft = frozen }, time.GetUtcNow(),
            cancellation => access.RequireAccessAsync(actor, cancellation), token);
        await access.RequireAccessAsync(actor, token);
        return result;
    }

    public static void Validate(TavernTemplateDraft draft, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (draft is null || draft.Context is null || draft.Instruct is null || draft.SystemPrompt is null ||
            draft.ContextPresets is not { Length: <= MaximumPresets } contexts ||
            draft.InstructPresets is not { Length: <= MaximumPresets } instructs ||
            draft.SystemPromptPresets is not { Length: <= MaximumPresets } systems || contexts.Length + instructs.Length + systems.Length > MaximumPresets)
            throw Invalid();
        Context(draft.Context); Instruct(draft.Instruct, draft.Context); SystemPrompt(draft.SystemPrompt);
        var ids = new HashSet<Guid>(); var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var preset in contexts)
        {
            token.ThrowIfCancellationRequested();
            if (preset is null || preset.Definition is null) throw Invalid();
            Preset(preset.Id, preset.Name); Context(preset.Definition);
            TavernTemplatePresetJson.ValidateSource(preset.Source, token);
        }
        names.Clear();
        foreach (var preset in instructs)
        {
            token.ThrowIfCancellationRequested();
            if (preset is null || preset.Definition is null) throw Invalid();
            Preset(preset.Id, preset.Name); Instruct(preset.Definition, new());
            TavernTemplatePresetJson.ValidateSource(preset.Source, token);
        }
        names.Clear();
        foreach (var preset in systems)
        {
            token.ThrowIfCancellationRequested();
            if (preset is null || preset.Definition is null) throw Invalid();
            Preset(preset.Id, preset.Name); SystemPrompt(preset.Definition);
            TavernTemplatePresetJson.ValidateSource(preset.Source, token);
        }
        if (draft.ContextPresetId is { } contextId && !contexts.Any(item => item.Id == contextId) ||
            draft.InstructPresetId is { } instructId && !instructs.Any(item => item.Id == instructId) ||
            draft.SystemPromptPresetId is { } systemId && !systems.Any(item => item.Id == systemId)) throw Invalid();
        if (JsonSerializer.SerializeToUtf8Bytes(draft).Length > MaximumBytes) throw Limit();

        void Preset(Guid id, string name)
        {
            Text(name, 512);
            if (id == Guid.Empty || !ids.Add(id) || string.IsNullOrWhiteSpace(name) || name.Length > 120 || !names.Add(name) ||
                name.Any(char.IsControl)) throw Invalid();
        }
        static void Context(TavernContextTemplate value)
        {
            Text(value.StoryString, TavernStoryTemplate.MaximumTemplateBytes);
            Text(value.ChatStart, TavernInstructFormatter.MaximumFieldBytes);
            Text(value.ExampleSeparator, TavernInstructFormatter.MaximumFieldBytes);
            if (value.StoryStringPosition is < -1 or > 2 || value.StoryStringRole is not ("system" or "user" or "assistant") ||
                value.StoryStringDepth is < 0 or > TavernContext.MaximumMessages) throw Invalid();
        }
        static void Instruct(TavernInstructSettings value, TavernContextTemplate context)
        {
            _ = new TavernInstructFormatter(value, new(context.ChatStart, context.ExampleSeparator, context.UseStopStrings,
                context.StoryStringPosition), new("", ""), text => text);
            foreach (var field in JsonSerializer.SerializeToElement(value).EnumerateObject())
                if (field.Value.ValueKind == JsonValueKind.String) Text(field.Value.GetString()!, TavernInstructFormatter.MaximumFieldBytes);
        }
        static void SystemPrompt(TavernSystemPromptTemplate value)
        {
            Text(value.Content, TavernInstructFormatter.MaximumFieldBytes);
            Text(value.PostHistory, TavernInstructFormatter.MaximumFieldBytes);
        }
    }
    private static void Text(string text, int maximum)
    {
        if (text is null || text.Contains('\0', StringComparison.Ordinal)) throw Invalid();
        if (text.Length > maximum || Encoding.UTF8.GetByteCount(text) > maximum) throw Limit();
        for (var i = 0; i < text.Length; i++)
        {
            if (!char.IsSurrogate(text[i])) continue;
            if (!char.IsHighSurrogate(text[i]) || i + 1 >= text.Length || !char.IsLowSurrogate(text[++i])) throw Invalid();
        }
    }
    internal static ArgumentException Invalid() => new("TAVERN_TEMPLATE_INVALID");
    internal static ArgumentException Limit() => new("TAVERN_TEMPLATE_LIMIT");
}
