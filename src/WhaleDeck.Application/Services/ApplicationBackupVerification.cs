using System.Text.Json;
using WhaleDeck.Domain.Entities;

namespace WhaleDeck.Application.Services;

public static class ApplicationBackupVerification
{
    public static bool Matches(BackupRecord original, string? resource, string? resultJson)
    {
        if (original.Status != "Succeeded" || original.JobId == Guid.Empty ||
            original.ChecksumAlgorithm != "SHA256" || original.SizeBytes is not > 0 ||
            original.Checksum is not { Length: 64 } checksum || checksum.Any(c => !char.IsAsciiHexDigitLower(c)) ||
            resource is null || !resource.StartsWith("application:", StringComparison.Ordinal) ||
            string.IsNullOrWhiteSpace(resultJson)) return false;

        var slug = resource["application:".Length..];
        var id = original.JobId.ToString("N");
        if (slug.Length is 0 or > 63 || slug[0] == '-' ||
            slug.Any(c => c != '-' && !char.IsAsciiLetterLower(c) && !char.IsAsciiDigit(c)) ||
            original.RelativePath != $"{slug}/{id}.tar.gz") return false;

        try
        {
            using var document = JsonDocument.Parse(resultJson);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return false;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in root.EnumerateObject())
                if (!seen.Add(property.Name)) return false;

            bool Is(string name, string expected) => root.TryGetProperty(name, out var field) &&
                field.ValueKind == JsonValueKind.String && field.ValueEquals(expected);
            return Is("slug", slug) && Is("backupId", id) && Is("relativePath", original.RelativePath) &&
                Is("checksumAlgorithm", "SHA256") && Is("checksum", checksum) &&
                root.TryGetProperty("sizeBytes", out var size) && size.ValueKind == JsonValueKind.Number &&
                size.TryGetInt64(out var bytes) && bytes == original.SizeBytes &&
                root.TryGetProperty("verified", out var verified) && verified.ValueKind == JsonValueKind.True;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
