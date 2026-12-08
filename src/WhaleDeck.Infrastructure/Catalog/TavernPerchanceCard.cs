using System.Buffers.Binary;
using System.IO.Compression;
using System.Text.Json;
using WhaleDeck.Application.Services;

namespace WhaleDeck.Infrastructure.Catalog;

internal static class TavernPerchanceCard
{
    internal static async Task<byte[]> ReadAsync(byte[] bytes, Uri source, CancellationToken token)
    {
        if (bytes.Length < 18 || bytes[0] != 0x1f || bytes[1] != 0x8b) throw Invalid();
        try
        {
            using var input = new MemoryStream(bytes, writable: false);
            using var decoded = new GZipStream(input, CompressionMode.Decompress);
            using var output = new MemoryStream();
            var block = new byte[16 * 1024];
            int count;
            while ((count = await decoded.ReadAsync(block, token)) != 0)
            {
                if (output.Length + count > TavernCharacterCard.MaximumBytes) throw Invalid();
                output.Write(block, 0, count);
            }
            if (BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(^4)) != output.Length) throw Invalid();

            using var json = JsonDocument.Parse(output.GetBuffer().AsMemory(0, (int)output.Length));
            if (json.RootElement.ValueKind != JsonValueKind.Object ||
                !json.RootElement.TryGetProperty("addCharacter", out var role) || role.ValueKind != JsonValueKind.Object)
                throw Invalid();

            var name = Text(role, "name").Trim();
            return JsonSerializer.SerializeToUtf8Bytes(new
            {
                spec = "chara_card_v2",
                spec_version = "2.0",
                data = new
                {
                    name = name.Length == 0 ? "Unnamed Perchance Character" : name,
                    description = Text(role, "roleInstruction"),
                    personality = Text(role, "reminderMessage"),
                    scenario = "",
                    first_mes = Greeting(role),
                    mes_example = "",
                    creator = Text(role, "metaTitle"),
                    creator_notes = Text(role, "metaDescription"),
                    avatar = PortraitAddress(role),
                    extensions = new { perchance = new { source = source.AbsoluteUri } }
                }
            });
        }
        catch (Exception error) when (error is IOException or InvalidDataException or JsonException) { throw Invalid(); }
    }

    private static string Text(JsonElement owner, string key) =>
        owner.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";

    private static string Greeting(JsonElement role)
    {
        if (!role.TryGetProperty("initialMessages", out var messages) || messages.ValueKind != JsonValueKind.Array)
            return "";
        foreach (var message in messages.EnumerateArray())
        {
            if (message.ValueKind != JsonValueKind.Object || Text(message, "author") != "ai") continue;
            if (message.TryGetProperty("hiddenFrom", out var hidden) && hidden.ValueKind == JsonValueKind.Array &&
                hidden.GetArrayLength() != 0)
                continue;
            return Text(message, "content");
        }
        return "";
    }

    private static string? PortraitAddress(JsonElement role)
    {
        if (!role.TryGetProperty("avatar", out var avatar) || avatar.ValueKind != JsonValueKind.Object) return null;
        var value = Text(avatar, "url");
        return value.Length <= 2048 && Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
            uri.Scheme == "https" && uri.HostNameType == UriHostNameType.Dns && uri.UserInfo.Length == 0 ? uri.AbsoluteUri : null;
    }

    private static ArgumentException Invalid() => new("TAVERN_CHARACTER_CARD_INVALID");
}
