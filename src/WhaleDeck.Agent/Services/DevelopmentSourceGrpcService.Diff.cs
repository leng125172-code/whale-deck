using System.Text;
using System.Text.Json;
using Grpc.Core;
using WhaleDeck.Contracts;
using WhaleDeck.Contracts.Agent.V1;

namespace WhaleDeck.Agent.Services;

public sealed partial class DevelopmentSourceGrpcService
{
    public override async Task<WorkspaceSourceMergePreview> PreviewMerge(WorkspaceSourceMergeRequest request, ServerCallContext context)
    {
        if (!DevelopmentSourceDiffBinding.IsValid(request))
            throw Error(StatusCode.InvalidArgument, "WORKSPACE_SOURCE_MERGE_SELECTION_INVALID");
        var output = await RunBoundHostAsync(DevelopmentSourceDiffBinding.HostInput(request), "mergepreview", context.CancellationToken);
        return ParseMergePreview(request, output);
    }

    public override async Task<WorkspaceSourceReceipt> PublishMerge(WorkspaceSourceMergeRequest request, ServerCallContext context)
    {
        if (!DevelopmentSourceDiffBinding.IsValidMergePublication(request))
            throw Error(StatusCode.InvalidArgument, "WORKSPACE_SOURCE_MERGE_SELECTION_INVALID");
        var output = await RunBoundHostAsync(DevelopmentSourceDiffBinding.HostInput(request), "publishmerge", context.CancellationToken);
        var receipt = ParseReceipt(request.Source, output, DevelopmentSourceBinding.PublishMerge);
        return receipt.MergeSha256 == request.MergeSha256 ? receipt : throw Error(StatusCode.DataLoss, "WORKSPACE_SOURCE_RECEIPT_INVALID");
    }

    public override async Task<WorkspaceSourceDiffPage> ReadDiff(WorkspaceSourceDiffRequest request, ServerCallContext context)
    {
        if (!DevelopmentSourceDiffBinding.IsValid(request))
            throw Error(StatusCode.InvalidArgument, "WORKSPACE_SOURCE_REQUEST_INVALID");
        var output = await RunBoundHostAsync(DevelopmentSourceDiffBinding.HostInput(request), "diff", context.CancellationToken);
        return ParseDiff(request, output);
    }

    public override async Task<WorkspaceSourceTextDiff> ReadTextDiff(WorkspaceSourceTextDiffRequest request, ServerCallContext context)
    {
        if (!DevelopmentSourceDiffBinding.IsValid(request))
            throw Error(StatusCode.InvalidArgument, "WORKSPACE_SOURCE_REQUEST_INVALID");
        var output = await RunBoundHostAsync(DevelopmentSourceDiffBinding.HostInput(request), "textdiff", context.CancellationToken);
        return ParseTextDiff(request, output);
    }

    private async Task<string> RunBoundHostAsync(byte[] header, string action, CancellationToken token)
    {
        var unit = Guid.NewGuid().ToString("N");
        try
        {
            return await RunHostAsync(header, action, unit, null, 110, token);
        }
        catch (RpcException error) when (error.StatusCode == StatusCode.DeadlineExceeded)
        {
            await StopHelperAsync(action, unit);
            throw;
        }
    }

    internal static WorkspaceSourceMergePreview ParseMergePreview(WorkspaceSourceMergeRequest request, string output)
    {
        try
        {
            if (Encoding.UTF8.GetByteCount(output) > DevelopmentSourceDiffBinding.MaximumHostMergeReplyBytes) throw new JsonException();
            using var document = JsonDocument.Parse(output, new JsonDocumentOptions { MaxDepth = 2, AllowDuplicateProperties = false });
            var root = document.RootElement;
            if (root.EnumerateObject().Count() != 13) throw new JsonException();
            var paths = root.GetProperty("keepLocal");
            if (paths.GetArrayLength() != request.KeepLocal.Count) throw new JsonException();
            var preview = new WorkspaceSourceMergePreview
            {
                WorkspaceId = root.GetProperty("workspaceId").GetString()!,
                ImportId = root.GetProperty("importId").GetString()!,
                PreviousImportId = root.GetProperty("previousImportId").GetString()!,
                PlanSha256 = root.GetProperty("planSha256").GetString()!,
                ContentSha256 = root.GetProperty("contentSha256").GetString()!,
                FileCount = root.GetProperty("fileCount").GetUInt32(),
                EntryCount = root.GetProperty("entryCount").GetUInt32(),
                TotalBytes = root.GetProperty("totalBytes").GetUInt64(),
                WorkContentSha256 = root.GetProperty("workContentSha256").GetString()!,
                CandidateContentSha256 = root.GetProperty("candidateContentSha256").GetString()!,
                RetainedEntries = root.GetProperty("retainedEntries").GetUInt32(),
                MergeSha256 = root.GetProperty("mergeSha256").GetString()!
            };
            preview.KeepLocal.AddRange(paths.EnumerateArray().Select(path => path.GetString()!));
            return DevelopmentSourceDiffBinding.Matches(request, preview) ? preview : throw new JsonException();
        }
        catch (Exception error) when (error is JsonException or ArgumentException or KeyNotFoundException or InvalidOperationException or FormatException)
        { throw Error(StatusCode.DataLoss, "WORKSPACE_SOURCE_MERGE_RECEIPT_INVALID"); }
    }

    internal static WorkspaceSourceTextDiff ParseTextDiff(WorkspaceSourceTextDiffRequest request, string output)
    {
        try
        {
            if (Encoding.UTF8.GetByteCount(output) > DevelopmentSourceDiffBinding.MaximumHostTextReplyBytes) throw new JsonException();
            using var document = JsonDocument.Parse(output, new JsonDocumentOptions { MaxDepth = 1, AllowDuplicateProperties = false });
            var root = document.RootElement;
            var reply = new WorkspaceSourceTextDiff
            {
                WorkspaceId = root.GetProperty("workspaceId").GetString()!,
                ImportId = root.GetProperty("importId").GetString()!,
                PreviousImportId = root.GetProperty("previousImportId").GetString()!,
                PlanSha256 = root.GetProperty("planSha256").GetString()!,
                Path = root.GetProperty("path").GetString()!,
                Status = root.GetProperty("status").GetString() switch
                {
                    "text" => WorkspaceSourceTextDiffStatus.Text,
                    "binary" => WorkspaceSourceTextDiffStatus.Binary,
                    "protected" => WorkspaceSourceTextDiffStatus.Protected,
                    "tooLarge" => WorkspaceSourceTextDiffStatus.TooLarge,
                    "nonFile" => WorkspaceSourceTextDiffStatus.NonFile,
                    _ => throw new JsonException()
                }
            };
            if (root.TryGetProperty("patch", out var patch)) reply.Patch = patch.GetString()!;
            if (root.EnumerateObject().Count() != (reply.HasPatch ? 7 : 6)) throw new JsonException();
            return DevelopmentSourceDiffBinding.Matches(request, reply) ? reply : throw new JsonException();
        }
        catch (Exception error) when (error is JsonException or ArgumentException or KeyNotFoundException or InvalidOperationException or FormatException)
        { throw Error(StatusCode.DataLoss, "WORKSPACE_SOURCE_DIFF_RECEIPT_INVALID"); }
    }

    internal static WorkspaceSourceDiffPage ParseDiff(WorkspaceSourceDiffRequest request, string output)
    {
        try
        {
            if (Encoding.UTF8.GetByteCount(output) > DevelopmentSourceDiffBinding.MaximumHostPageBytes) throw new JsonException();
            using var document = JsonDocument.Parse(output, new JsonDocumentOptions { MaxDepth = 4, AllowDuplicateProperties = false });
            var root = document.RootElement;
            if (root.EnumerateObject().Count() != 9) throw new JsonException();
            var page = new WorkspaceSourceDiffPage
            {
                WorkspaceId = root.GetProperty("workspaceId").GetString()!,
                ImportId = root.GetProperty("importId").GetString()!,
                PreviousImportId = root.GetProperty("previousImportId").GetString()!,
                PlanSha256 = root.GetProperty("planSha256").GetString()!,
                Offset = root.GetProperty("offset").GetUInt32(),
                VisibleEntries = root.GetProperty("visibleEntries").GetUInt32(),
                RedactedEntries = root.GetProperty("redactedEntries").GetUInt32()
            };
            var next = root.GetProperty("nextOffset");
            if (next.ValueKind != JsonValueKind.Null) page.NextOffset = next.GetUInt32();
            foreach (var row in root.GetProperty("entries").EnumerateArray())
            {
                if (page.Entries.Count >= request.Limit || row.EnumerateObject().Count() != 4) throw new JsonException();
                page.Entries.Add(new WorkspaceSourceDiffEntry
                {
                    Path = row.GetProperty("path").GetString()!,
                    Change = row.GetProperty("change").GetString() switch
                    {
                        "added" => WorkspaceSourceDiffChange.Added,
                        "removed" => WorkspaceSourceDiffChange.Removed,
                        "changed" => WorkspaceSourceDiffChange.Changed,
                        _ => throw new JsonException()
                    },
                    Before = ParseDiffNode(row.GetProperty("before")),
                    After = ParseDiffNode(row.GetProperty("after"))
                });
            }
            return DevelopmentSourceDiffBinding.Matches(request, page) ? page : throw new JsonException();
        }
        catch (Exception error) when (error is JsonException or ArgumentException or KeyNotFoundException or InvalidOperationException or FormatException)
        { throw Error(StatusCode.DataLoss, "WORKSPACE_SOURCE_DIFF_RECEIPT_INVALID"); }
    }

    private static WorkspaceSourceDiffNode? ParseDiffNode(JsonElement node)
    {
        if (node.ValueKind == JsonValueKind.Null) return null;
        var count = node.EnumerateObject().Count();
        return node.GetProperty("kind").GetString() switch
        {
            "Directory" when count == 1 => new() { Kind = WorkspaceSourceDiffKind.Directory },
            "File" when count == 3 => new()
            {
                Kind = WorkspaceSourceDiffKind.File,
                SizeBytes = node.GetProperty("sizeBytes").GetUInt64(),
                Executable = node.GetProperty("executable").GetBoolean()
            },
            _ => throw new JsonException()
        };
    }
}
