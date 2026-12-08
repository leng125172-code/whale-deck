namespace WhaleDeck.Infrastructure.Catalog;

internal static class TavernCommunityCardUrls
{
    internal const string ChubFiles = "avatars.charhub.io";
    internal const string Risu = "realm.risuai.net";
    internal const string PygmalionExport = "server.pygmalion.chat";
    internal const string PygmalionAssets = "assets.pygmalion.chat";
    internal const string AiccFiles = "api.aicharactercards.com";
    internal const string PerchanceFiles = "user.uploads.dev";

    internal const string ChubSite = "chub.ai";
    internal const string PygmalionSite = "pygmalion.chat";

    internal static Uri? Resolve(Uri shared)
    {
        var path = shared.AbsolutePath.Trim('/').Split('/');
        return shared.IdnHost switch
        {
            ChubSite or "www.chub.ai" or "characterhub.org" or "www.characterhub.org" => Chub(path),
            Risu => RisuCharacter(path),
            PygmalionSite or "www.pygmalion.chat" => Pygmalion(path),
            "aicharactercards.com" or "www.aicharactercards.com" => Aicc(path),
            "perchance.org" or "www.perchance.org" => Perchance(path, shared.Query),
            _ => null
        };
    }

    private static Uri Chub(string[] path)
    {
        var id = path switch
        {
            ["characters", var owner, var card] => (owner, card),
            [var owner, var card] when owner is not ("lorebooks" or "characters") => (owner, card),
            _ => throw Invalid()
        };
        if (!IsSlug(id.Item1) || !IsSlug(id.Item2)) throw Invalid();
        return new Uri($"https://{ChubFiles}/avatars/{id.Item1}/{id.Item2}/chara_card_v2.png");
    }

    private static Uri Perchance(string[] path, string query)
    {
        if (path is not ["ai-character-chat"]) throw Invalid();
        var data = query.TrimStart('?').Split('&')
            .Where(field => field.StartsWith("data=", StringComparison.Ordinal)).ToArray();
        if (data.Length != 1) throw Invalid();
        var share = Uri.UnescapeDataString(data[0][5..]);
        var slug = share[(share.LastIndexOf('~') + 1)..];
        if (slug.Length != 35 || !slug.EndsWith(".gz", StringComparison.Ordinal) || !slug[..32].All(char.IsAsciiHexDigit))
            throw Invalid();
        return new Uri($"https://{PerchanceFiles}/file/{slug.ToLowerInvariant()}");
    }

    private static Uri Aicc(string[] path)
    {
        if (path is not ["cards", var id] || id.Length is < 1 or > 12 || id[0] == '0' || !id.All(char.IsAsciiDigit))
            throw Invalid();
        return new Uri($"https://{AiccFiles}/api/cards/{id}/download?format=st");
    }

    private static Uri RisuCharacter(string[] path)
    {
        if (path is not ["character", var id] || (!IsUuid(id) && (id.Length != 64 || !id.All(char.IsAsciiHexDigit))))
            throw Invalid();
        return new Uri($"https://{Risu}/api/v1/download/png-v3/{id}?non_commercial=true");
    }

    private static Uri Pygmalion(string[] path)
    {
        if (path is not ["character", var id] || !IsUuid(id)) throw Invalid();
        return new Uri($"https://{PygmalionExport}/api/export/character/{id}/v2");
    }

    internal static Uri PygmalionPortrait(string uri)
    {
        if (!Uri.TryCreate(uri, UriKind.Absolute, out var address) || address.IdnHost != PygmalionAssets ||
            address.Query.Length != 0 || address.AbsolutePath.Split('/') is not ["", var id] || !IsUuid(id))
            throw Invalid();
        return address;
    }

    private static bool IsSlug(string value) => value.Length is > 0 and <= 128 && char.IsAsciiLetterOrDigit(value[0]) &&
        value.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_' or '.');

    private static bool IsUuid(string value) => Guid.TryParseExact(value, "D", out var id) && id != Guid.Empty;

    private static ArgumentException Invalid() => new("TAVERN_CARD_LINK_INVALID");
}
