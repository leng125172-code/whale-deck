using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using WhaleDeck.Application.Models;

namespace WhaleDeck.Application.Services;

public sealed record TavernPersonaBackup(string Format, int SchemaVersion, TavernPersonaDraft Draft);
public sealed record RestoreTavernPersonas(long ExpectedVersion, JsonElement Backup);
public sealed record TavernPersonaRestoreResult(TavernPersonaSettings Settings, int SkippedCharacterConnections);

public sealed partial class TavernPersonas
{
    public const int MaximumBackupBytes = MaximumBytes + 4096;
    private static readonly JsonSerializerOptions BackupJson = new(JsonSerializerDefaults.Web)
    {
        MaxDepth = 16,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    public async Task<byte[]> ExportAsync(TerminalActor actor, CancellationToken token)
    {
        await access.RequireAccessAsync(actor, token);
        var settings = await repository.ExportAsync(actor, time.GetUtcNow(), current => access.RequireAccessAsync(actor, current), token);
        var result = JsonSerializer.SerializeToUtf8Bytes(new TavernPersonaBackup("whaledeck.personas", 1, settings.Draft), BackupJson);
        await access.RequireAccessAsync(actor, token);
        return result;
    }

    public async Task<TavernPersonaRestoreResult> RestoreAsync(TerminalActor actor, RestoreTavernPersonas command, CancellationToken token)
    {
        await access.RequireAccessAsync(actor, token);
        if (command.ExpectedVersion < 0) throw BackupInvalid();
        var draft = ParseBackup(command.Backup);
        var result = await repository.RestoreAsync(actor, new(command.ExpectedVersion, draft), time.GetUtcNow(),
            current => access.RequireAccessAsync(actor, current), token);
        await access.RequireAccessAsync(actor, token);
        return new(result, draft.CharacterConnections!.Length - result.Draft.CharacterConnections!.Length);
    }

    public static TavernPersonaDraft ParseBackup(JsonElement input)
    {
        if (input.ValueKind != JsonValueKind.Object || Encoding.UTF8.GetByteCount(input.GetRawText()) > MaximumBackupBytes)
            throw BackupInvalid();
        try
        {
            UniqueProperties(input, 0);
            var backup = input.Deserialize<TavernPersonaBackup>(BackupJson);
            if (backup is not { Format: "whaledeck.personas", SchemaVersion: 1, Draft: not null }) throw BackupInvalid();
            Validate(backup.Draft);
            var draft = TavernPersonaBindings.Normalize(backup.Draft);
            Validate(draft);
            return draft;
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
