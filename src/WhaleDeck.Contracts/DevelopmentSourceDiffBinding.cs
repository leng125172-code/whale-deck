using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Google.Protobuf;
using WhaleDeck.Contracts.Agent.V1;

namespace WhaleDeck.Contracts;

public static class DevelopmentSourceDiffBinding
{
    public const uint MaximumEntries = 20000;
    public const uint MaximumPageSize = 50;
    public const int MaximumHostPageBytes = 49 * 1024;
    public const int MaximumHostTextReplyBytes = 58 * 1024;
    public const int MaximumPatchBytes = 48 * 1024;
    public const int MaximumMergePaths = 32;
    public const int MaximumHostMergeReplyBytes = 26 * 1024;
    private const int MaximumTextRequestBytes = 10 * 1024;
    private const int MaximumMergeRequestBytes = 24 * 1024;
    private static readonly JsonSerializerOptions HostTextJson = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static string Hash(WorkspaceSourceDiffRequest request) =>
        Convert.ToHexString(SHA256.HashData(request.ToByteArray()));

    public static string Hash(WorkspaceSourceTextDiffRequest request) =>
        Convert.ToHexString(SHA256.HashData(request.ToByteArray()));

    public static string Hash(WorkspaceSourceMergeRequest request) =>
        Convert.ToHexString(SHA256.HashData(request.ToByteArray()));

    public static bool IsValid(WorkspaceSourceMergeRequest request) =>
        request.MergeSha256.Length == 0 && !request.RecoverOnly &&
        ValidMerge(request, DevelopmentSourceBinding.PreviewMerge, MaximumMergeRequestBytes);

    public static bool IsValidMergePublication(WorkspaceSourceMergeRequest request) =>
        DevelopmentSourceBinding.IsDigest(request.MergeSha256) &&
        ValidMerge(request, DevelopmentSourceBinding.PublishMerge, MaximumMergeRequestBytes + 128);

    private static bool ValidMerge(WorkspaceSourceMergeRequest request, string method, int maximumBytes)
    {
        if (request.Source is null || request.Source.CalculateSize() > DevelopmentSourceBinding.MaximumHeaderBytes ||
            !DevelopmentSourceBinding.IsValid(request.Source, method) ||
            request.KeepLocal.Count is < 1 or > MaximumMergePaths || request.CalculateSize() >= maximumBytes ||
            request.KeepLocal.Any(path => !ValidPath(path)))
            return false;
        var paths = request.KeepLocal.ToHashSet(StringComparer.Ordinal);
        return paths.Count == request.KeepLocal.Count &&
            !paths.Any(path => paths.Any(parent => path.StartsWith(parent + "/", StringComparison.Ordinal))) &&
            HostInput(request).Length < maximumBytes;
    }

    public static byte[] HostInput(WorkspaceSourceMergeRequest request)
    {
        var fields = DevelopmentSourceBinding.HostFields(request.Source);
        fields.Add("keepLocal", request.KeepLocal);
        if (request.MergeSha256.Length > 0) fields.Add("mergeSha256", request.MergeSha256);
        if (request.RecoverOnly) fields.Add("recoverOnly", true);
        return JsonSerializer.SerializeToUtf8Bytes(fields, HostTextJson);
    }

    public static bool Matches(WorkspaceSourceMergeRequest request, WorkspaceSourceMergePreview reply) =>
        reply.WorkspaceId == request.Source.Storage.WorkspaceId && reply.ImportId == request.Source.ImportId &&
        reply.PreviousImportId == request.Source.PreviousImportId && reply.PlanSha256 == request.Source.PlanSha256 &&
        reply.KeepLocal.Count == request.KeepLocal.Count &&
        reply.KeepLocal.ToHashSet(StringComparer.Ordinal).SetEquals(request.KeepLocal) &&
        DevelopmentSourceBinding.IsDigest(reply.ContentSha256) && DevelopmentSourceBinding.IsDigest(reply.MergeSha256) &&
        DevelopmentSourceBinding.IsDigest(reply.WorkContentSha256) && DevelopmentSourceBinding.IsDigest(reply.CandidateContentSha256) &&
        reply.FileCount > 0 && reply.FileCount <= reply.EntryCount && reply.EntryCount < MaximumEntries / 2 &&
        reply.RetainedEntries >= request.KeepLocal.Count && reply.RetainedEntries < MaximumEntries &&
        reply.TotalBytes <= Math.Min(DevelopmentSourceBinding.MaximumExpandedBytes, request.Source.Storage.DiskMib * 1024UL * 1024);

    public static bool IsValid(WorkspaceSourceDiffRequest request) => request.Source is not null &&
        request.CalculateSize() <= DevelopmentSourceBinding.MaximumHeaderBytes &&
        DevelopmentSourceBinding.IsValid(request.Source, DevelopmentSourceBinding.ReadDiff) &&
        request.Offset < MaximumEntries && request.Limit is > 0 and <= MaximumPageSize;

    public static byte[] HostInput(WorkspaceSourceDiffRequest request)
    {
        var fields = DevelopmentSourceBinding.HostFields(request.Source);
        fields.Add("offset", request.Offset);
        fields.Add("limit", request.Limit);
        return JsonSerializer.SerializeToUtf8Bytes(fields);
    }

    public static bool IsValid(WorkspaceSourceTextDiffRequest request) => request.Source is not null &&
        request.Source.CalculateSize() <= DevelopmentSourceBinding.MaximumHeaderBytes &&
        DevelopmentSourceBinding.IsValid(request.Source, DevelopmentSourceBinding.ReadTextDiff) &&
        ValidPath(request.Path) && HostInput(request).Length < MaximumTextRequestBytes;

    public static byte[] HostInput(WorkspaceSourceTextDiffRequest request)
    {
        var fields = DevelopmentSourceBinding.HostFields(request.Source);
        fields.Add("path", request.Path);
        return JsonSerializer.SerializeToUtf8Bytes(fields, HostTextJson);
    }

    public static bool Matches(WorkspaceSourceTextDiffRequest request, WorkspaceSourceTextDiff reply) =>
        reply.WorkspaceId == request.Source.Storage.WorkspaceId && reply.ImportId == request.Source.ImportId &&
        reply.PreviousImportId == request.Source.PreviousImportId && reply.PlanSha256 == request.Source.PlanSha256 &&
        reply.Path == request.Path &&
        (reply.Status switch
        {
            WorkspaceSourceTextDiffStatus.Text => reply.HasPatch && ValidPatch(reply.Patch),
            WorkspaceSourceTextDiffStatus.Binary or WorkspaceSourceTextDiffStatus.Protected or
                WorkspaceSourceTextDiffStatus.TooLarge or WorkspaceSourceTextDiffStatus.NonFile => !reply.HasPatch,
            _ => false
        });

    private static bool ValidPatch(string patch) => patch.Length == 0 ||
        Encoding.UTF8.GetByteCount(patch) <= MaximumPatchBytes &&
        patch.StartsWith("--- current\n+++ candidate\n@@ ", StringComparison.Ordinal) &&
        patch.EndsWith('\n') &&
        patch.Replace("\r\n", "\n", StringComparison.Ordinal).EnumerateRunes().All(rune =>
            rune.Value is '\n' or '\t' || Rune.GetUnicodeCategory(rune) is not
                (UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator));

    public static bool Matches(WorkspaceSourceDiffRequest request, WorkspaceSourceDiffPage page)
    {
        if (page.WorkspaceId != request.Source.Storage.WorkspaceId || page.ImportId != request.Source.ImportId ||
            page.PreviousImportId != request.Source.PreviousImportId || page.PlanSha256 != request.Source.PlanSha256 ||
            page.Offset != request.Offset || page.VisibleEntries >= MaximumEntries ||
            page.RedactedEntries >= MaximumEntries - page.VisibleEntries || page.Offset > page.VisibleEntries ||
            page.Entries.Count > request.Limit || page.Entries.Count > page.VisibleEntries - page.Offset)
            return false;
        var end = page.Offset + (uint)page.Entries.Count;
        if (end < page.VisibleEntries ? !page.HasNextOffset || page.NextOffset != end || end == page.Offset : page.HasNextOffset)
            return false;
        var paths = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in page.Entries)
        {
            if (!ValidPath(entry.Path) || !paths.Add(entry.Path) ||
                entry.Before is not null && !ValidNode(entry.Before) ||
                entry.After is not null && !ValidNode(entry.After))
                return false;
            if (entry.Change switch
                {
                    WorkspaceSourceDiffChange.Added => entry.Before is not null || entry.After is null,
                    WorkspaceSourceDiffChange.Removed => entry.Before is null || entry.After is not null,
                    WorkspaceSourceDiffChange.Changed => entry.Before is null || entry.After is null,
                    _ => true
                })
                return false;
        }
        return true;
    }

    private static bool ValidNode(WorkspaceSourceDiffNode node) => node.Kind switch
    {
        WorkspaceSourceDiffKind.Directory => node.SizeBytes == 0 && !node.Executable,
        WorkspaceSourceDiffKind.File => node.SizeBytes <= 1024UL * 1024 * 1024,
        _ => false
    };

    private static bool ValidPath(string path)
    {
        if (path.Length == 0 || Encoding.UTF8.GetByteCount(path) > 4096 || path.Contains('\\') || path.Contains(':'))
            return false;
        var parts = path.Split('/');
        return parts.Length <= 32 && parts.All(part => part is not ("" or "." or "..") &&
            Encoding.UTF8.GetByteCount(part) <= 255) &&
            path.EnumerateRunes().All(rune => Rune.GetUnicodeCategory(rune) is not
                (UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator));
    }
}
