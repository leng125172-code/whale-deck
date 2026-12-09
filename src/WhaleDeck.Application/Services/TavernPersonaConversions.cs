using System.Text.RegularExpressions;
using WhaleDeck.Application.Models;

namespace WhaleDeck.Application.Services;

public sealed record TavernPersonaConversionSource(Guid Id, long Version, string Name, string Description, bool HasAvatar);
public sealed record TavernPersonaConversionSnapshot(TavernPersonaConversionSource Source, TavernPersonaSettings Settings);
public sealed record TavernPersonaConversionTarget(Guid Id, string Name);
public sealed record TavernPersonaConversionPreview(TavernPersonaConversionSource Source, long SettingsVersion,
    bool HasMacros, TavernPersonaConversionTarget[] Existing);
public sealed record ConvertTavernCharacterPersona(long ExpectedVersion, long CharacterVersion, Guid PersonaId,
    bool ReplaceExisting = false, bool? SwapMacros = null);

public static partial class TavernPersonaConversions
{
    [GeneratedRegex(@"\{\{(?:char|user)\}\}", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex IdentityMacro();

    public static bool HasMacros(string description) => IdentityMacro().IsMatch(description);

    public static byte[]? CopyAvatar(byte[]? bytes, CancellationToken token)
    {
        if (bytes is null) return null;
        if (bytes.Length > TavernPngCard.MaximumImageBytes) throw new ArgumentException("TAVERN_PERSONA_AVATAR_INVALID");
        try { return TavernPngCard.ReadImage(bytes, token); }
        catch (ArgumentException error) { throw new ArgumentException("TAVERN_PERSONA_AVATAR_INVALID", error); }
    }

    public static TavernPersona Create(TavernPersonaConversionSource source, Guid id, bool? swap)
    {
        if (HasMacros(source.Description) && swap is null)
            throw new InvalidOperationException("TAVERN_PERSONA_MACRO_CHOICE_REQUIRED");
        var description = swap == true
            ? IdentityMacro().Replace(source.Description, match => match.Value.Equals("{{char}}", StringComparison.OrdinalIgnoreCase)
                ? "{{user}}" : "{{char}}") : source.Description;
        return new(id, source.Name, "", description, "prompt", 2, "system");
    }
}

public sealed partial class TavernPersonas
{
    public async Task<TavernPersonaConversionPreview> ReadConversionAsync(TerminalActor actor, Guid character, CancellationToken token)
    {
        await access.RequireAccessAsync(actor, token);
        if (character == Guid.Empty) throw new ArgumentException("TAVERN_PERSONA_INVALID");
        var snapshot = await repository.ReadConversionAsync(actor.Subject, character, token);
        var result = new TavernPersonaConversionPreview(snapshot.Source, snapshot.Settings.Version,
            TavernPersonaConversions.HasMacros(snapshot.Source.Description), snapshot.Settings.Draft.Personas!
                .Where(item => item.Name == snapshot.Source.Name).Select(item => new TavernPersonaConversionTarget(item.Id, item.Name!)).ToArray());
        await access.RequireAccessAsync(actor, token);
        return result;
    }

    public async Task<TavernPersonaSettings> ConvertAsync(TerminalActor actor, Guid character, ConvertTavernCharacterPersona command, CancellationToken token)
    {
        await access.RequireAccessAsync(actor, token);
        if (character == Guid.Empty || command.PersonaId == Guid.Empty || command.CharacterVersion < 1 || command.ExpectedVersion < 0)
            throw new ArgumentException("TAVERN_PERSONA_INVALID");
        var result = await repository.ConvertAsync(actor, character, command, time.GetUtcNow(), current => access.RequireAccessAsync(actor, current), token);
        await access.RequireAccessAsync(actor, token);
        return result;
    }
}
