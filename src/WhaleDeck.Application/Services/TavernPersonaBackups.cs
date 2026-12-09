using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using WhaleDeck.Application.Models;

namespace WhaleDeck.Application.Services;

public sealed record TavernPersonaWorldBookReference(Guid PersonaId, Guid? BookId);
public sealed record TavernPersonaWorldBookBinding(Guid PersonaId, long Version, Guid? BookId);
public sealed record TavernPersonaBackup(string Format, int SchemaVersion, TavernPersonaDraft Draft,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] TavernPersonaWorldBookReference[]? WorldBooks = null);
public sealed record RestoreTavernPersonas(long ExpectedVersion, JsonElement Backup,
    TavernPersonaWorldBookBinding[]? ExpectedWorldBookBindings = null);
public sealed record TavernPersonaRestoreResult(TavernPersonaSettings Settings, int SkippedCharacterConnections,
    int SkippedWorldBookConnections = 0);

public sealed partial class TavernPersonas
{
    public const int MaximumBackupBytes = MaximumBytes + 16 * 1024;
    private static readonly JsonSerializerOptions BackupJson = new(JsonSerializerDefaults.Web)
    {
        MaxDepth = 16,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    public async Task<byte[]> ExportAsync(TerminalActor actor, CancellationToken token)
    {
        await access.RequireAccessAsync(actor, token);
        var settings = await repository.ExportAsync(actor, time.GetUtcNow(), current => access.RequireAccessAsync(actor, current), token);
        var references = settings.WorldBookBindings!.Select(item => new TavernPersonaWorldBookReference(item.PersonaId, item.BookId)).ToArray();
        var result = JsonSerializer.SerializeToUtf8Bytes(new TavernPersonaBackup("whaledeck.personas", 2, settings.Draft, references), BackupJson);
        if (result.Length > MaximumBackupBytes) throw BackupInvalid();
        await access.RequireAccessAsync(actor, token);
        return result;
    }

    public async Task<TavernPersonaRestoreResult> RestoreAsync(TerminalActor actor, RestoreTavernPersonas command, CancellationToken token)
    {
        await access.RequireAccessAsync(actor, token);
        if (command.ExpectedVersion < 0) throw BackupInvalid();
        var backup = ParseConfigurationBackup(command.Backup);
        var draft = backup.Draft;
        if (backup.SchemaVersion == 2 && (command.ExpectedWorldBookBindings is not { Length: <= 64 } expected ||
            expected.Any(item => item is null || item.PersonaId == Guid.Empty || item.Version < 0 || item.BookId == Guid.Empty) ||
            expected.Select(item => item.PersonaId).Distinct().Count() != expected.Length)) throw BackupInvalid();
        var result = await repository.RestoreAsync(actor, new(command.ExpectedVersion, draft), backup.WorldBooks,
            command.ExpectedWorldBookBindings, time.GetUtcNow(),
            current => access.RequireAccessAsync(actor, current), token);
        await access.RequireAccessAsync(actor, token);
        return new(result, draft.CharacterConnections!.Length - result.Draft.CharacterConnections!.Length,
            backup.WorldBooks?.Count(item => item.BookId.HasValue &&
                !result.WorldBookBindings!.Any(binding => binding.PersonaId == item.PersonaId && binding.BookId == item.BookId)) ?? 0);
    }

    public static TavernPersonaDraft ParseBackup(JsonElement input) => ParseConfigurationBackup(input).Draft;

    public static TavernPersonaBackup ParseConfigurationBackup(JsonElement input)
    {
        if (input.ValueKind != JsonValueKind.Object || Encoding.UTF8.GetByteCount(input.GetRawText()) > MaximumBackupBytes)
            throw BackupInvalid();
        try
        {
            UniqueProperties(input, 0);
            var backup = input.Deserialize<TavernPersonaBackup>(BackupJson);
            if (backup is not { Format: "whaledeck.personas", SchemaVersion: 1 or 2, Draft: not null }) throw BackupInvalid();
            Validate(backup.Draft);
            var draft = TavernPersonaBindings.Normalize(backup.Draft);
            Validate(draft);
            if (backup.SchemaVersion == 1 && backup.WorldBooks is not null) throw BackupInvalid();
            if (backup.SchemaVersion == 2)
            {
                var ids = draft.Personas!.Select(item => item.Id).ToHashSet();
                if (backup.WorldBooks is not { Length: <= 64 } references || references.Length != ids.Count ||
                    references.Any(item => item is null || !ids.Contains(item.PersonaId) || item.BookId == Guid.Empty) ||
                    references.Select(item => item.PersonaId).Distinct().Count() != references.Length) throw BackupInvalid();
            }
            return backup with { Draft = draft };
        }
        catch (JsonException) { throw BackupInvalid(); }
    }

    private static void UniqueProperties(JsonElement element, int depth)
    {
        if (depth > 16) throw BackupInvalid();
        if (element.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var property in element.EnumerateObject())
            {
                if (!names.Add(property.Name)) throw BackupInvalid();
                UniqueProperties(property.Value, depth + 1);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
            foreach (var item in element.EnumerateArray()) UniqueProperties(item, depth + 1);
    }

    private static ArgumentException BackupInvalid() => new("TAVERN_PERSONA_BACKUP_INVALID");
}
