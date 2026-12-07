using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace WhaleDeck.Application.Development;

public static class WorkspaceRunReportExport
{
    public const int MaximumReportBytes = 512 * 1024;
    public const int MaximumBundleBytes = 2 * MaximumReportBytes + 4 * 1024;
    private static readonly DateTimeOffset ZipEntryTime = new(1980, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter(namingPolicy: null, allowIntegerValues: false) }
    };

    public static byte[] ToJson(WorkspaceRunReport report) => JsonSerializer.SerializeToUtf8Bytes(report, Json);

    public static WorkspaceReportDownload ToDiagnosticsBundle(Guid workspaceId, Guid runId, int reportSchemaVersion,
        DateTimeOffset finalizedAtUtc, WorkspaceReportDownload json, WorkspaceReportDownload markdown)
    {
        if (json.RetainUntilUtc != markdown.RetainUntilUtc ||
            json.Content.Length is 0 or > MaximumReportBytes || markdown.Content.Length is 0 or > MaximumReportBytes)
            throw new InvalidDataException("WORKSPACE_REPORT_STORAGE_INTEGRITY");
        var manifest = JsonSerializer.SerializeToUtf8Bytes(new
        {
            schemaVersion = 1,
            workspaceId,
            runId,
            reportSchemaVersion,
            finalizedAtUtc,
            retainUntilUtc = json.RetainUntilUtc,
            contentScope = "StructuredWorkspaceReport",
            entries = new[]
            {
                new { name = "report.json", sizeBytes = json.Content.Length, sha256 = json.Sha256 },
                new { name = "report.md", sizeBytes = markdown.Content.Length, sha256 = markdown.Sha256 }
            }
        }, Json);
        using var output = new MemoryStream();
        using (var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            Add("report.json", json.Content);
            Add("report.md", markdown.Content);
            Add("manifest.json", manifest);

            void Add(string name, byte[] content)
            {
                var entry = zip.CreateEntry(name, CompressionLevel.NoCompression);
                entry.LastWriteTime = ZipEntryTime;
                using var stream = entry.Open();
                stream.Write(content);
            }
        }
        if (output.Length > MaximumBundleBytes)
            throw new InvalidDataException("WORKSPACE_REPORT_EXPORT_LIMIT");
        var bytes = output.ToArray();
        return new(bytes, Convert.ToHexStringLower(SHA256.HashData(bytes)), json.RetainUntilUtc);
    }

    public static string ToMarkdown(WorkspaceRunReport report)
    {
        var output = new StringBuilder();
        output.Append("# 开发空间运行报告\n\n");
        Field(output, "报告版本", Number(report.SchemaVersion));
        Field(output, "工作空间", report.WorkspaceId.ToString("D"));
        Field(output, "运行", report.RunId.ToString("D"));
        Field(output, "任务", report.JobId.ToString("D"));
        Field(output, "跟踪 ID", report.TraceId);
        Field(output, "执行主体", report.ActorSubject);
        Field(output, "开始 UTC", Time(report.StartedAtUtc));
        Field(output, "报告结算 UTC", Time(report.FinalizedAtUtc));
        Field(output, "保留至 UTC", Time(report.RetainUntilUtc));
        Field(output, "运行状态", report.Outcome.ToString());
        Field(output, "运行退出码", Number(report.ExitCode));

        output.Append("\n## 源码与环境\n\n");
        Field(output, "源码指纹", report.Source.Fingerprint);
        Field(output, "Git 提交", report.Source.GitCommit);
        Field(output, "工作树有未提交修改", Fact(report.Source.Dirty));
        Field(output, "运行期间源码变化", Fact(report.Source.ChangedDuringRun));
        Field(output, "环境摘要", report.Environment.Digest);
        Field(output, "环境版本", Number(report.Environment.Version));
        foreach (var tool in report.Environment.Tools)
        {
            Field(output, "工具 " + Code(tool.Name), tool.Version);
            if (tool.ImageDigest is { } imageDigest)
                Field(output, "锁定镜像 " + Code(tool.Name), imageDigest);
        }

        if (report.Source.DependencyLocks is { } dependencyLocks)
        {
            output.Append("\n### 启动时的依赖锁文件\n\n");
            if (dependencyLocks.Files.IsEmpty && !dependencyLocks.Limited)
                output.Append("未发现受支持的依赖锁文件。\n");
            foreach (var file in dependencyLocks.Files)
                Field(output, Code(file.File), file.Sha256);
            if (dependencyLocks.Limited) output.Append("部分候选未纳入报告。\n");
        }

        if (report.Reproduction is { } reproduction)
        {
            output.Append("\n## 空间内复现\n\n请核对上面的源码指纹和环境摘要，再从开发空间根目录执行。\n\n");
            Field(output, "运行时", reproduction.Runtime);
            Field(output, "任务类型", reproduction.Task);
            Field(output, "原任务 CPU 毫核", Number(reproduction.CpuMillis));
            Field(output, "原任务内存 MiB", Number(reproduction.MemoryMiB));
            Field(output, "原任务超时秒", Number(reproduction.DeadlineSeconds));
            output.Append("\n```sh\n").Append(reproduction.Script).Append("\n```\n");
        }

        output.Append("\n## 步骤与测试\n");
        if (report.Steps.IsEmpty) output.Append("\n暂无步骤记录。\n");
        foreach (var step in report.Steps)
        {
            output.Append("\n### ").Append(Code(step.Key)).Append("\n\n");
            Field(output, "步骤 ID", step.StepId.ToString("D"));
            Field(output, "步骤状态", step.Outcome.ToString());
            Field(output, "开始 UTC", Time(step.StartedAtUtc));
            Field(output, "结束 UTC", Time(step.FinishedAtUtc));
            Field(output, "耗时毫秒", step.DurationMilliseconds?.ToString("0.####", CultureInfo.InvariantCulture));
            Field(output, "退出码", Number(step.ExitCode));
            if (step.CollectionSha256 is { } sha256) Field(output, "采集包 SHA256", sha256);

            foreach (var test in step.Tests)
            {
                var coverageArtifact = test.Format is WorkspaceTestFormat.Cobertura or WorkspaceTestFormat.Lcov;
                output.Append(coverageArtifact ? "\n#### 覆盖率工件 " : "\n#### 测试工件 ")
                    .Append(Code(test.ArtifactId.ToString("D"))).Append("\n\n");
                Field(output, "格式", test.Format.ToString());
                Field(output, "工件核对", test.Integrity.ToString());
                if (test.Collection is { } collection) Field(output, "采集状态", collection.ToString());
                if (test.Result is not { } result) continue;
                Field(output, "解析状态", result.State.ToString());
                Field(output, "工件 SHA256", result.ArtifactSha256);
                if (result.Coverage is { } coverage)
                {
                    Field(output, "行覆盖", Ratio(coverage.Lines));
                    Field(output, "分支覆盖", Ratio(coverage.Branches));
                }
                if (result.Counts is not { } counts) continue;
                Field(output, "观测用例", Number(counts.Total));
                Field(output, "通过", Number(counts.Passed));
                Field(output, "失败", Number(counts.Failed));
                Field(output, "错误", Number(counts.Errors));
                Field(output, "跳过", Number(counts.Skipped));
                Field(output, "其他", Number(counts.Other));
                foreach (var issue in result.Issues ?? [])
                    Field(output, "问题用例 " + Number(issue.CaseOrdinal), issue.Outcome.ToString());
                if (result.IssuesTruncated) output.Append("- 问题用例列表已截断。\n");
            }
        }

        if (report.Diagnostics is { } diagnostics)
        {
            output.Append("\n## 运行诊断\n\n");
            if (diagnostics.Observations is { } observed)
            {
                Field(output, "输出字节", Number(observed.OutputBytes));
                Field(output, "已扫描字节", Number(observed.ScannedBytes));
                Field(output, "扫描上限字节", Number(observed.ScanLimitBytes));
                Field(output, "达到扫描上限", Fact(observed.ScanLimited));
                Field(output, "错误代码列表截断", Fact(observed.ErrorCodesLimited));
                foreach (var code in observed.UntrustedErrorCodes) Field(output, "输出中的错误代码", code);
                foreach (var category in observed.UntrustedCategories) Field(output, "输出线索", category);
                if (observed.Locations is { } locations)
                {
                    foreach (var location in locations.Items)
                        Field(output, "输出中的诊断位置",
                            FormattableString.Invariant($"{location.File}:{location.Line}:{location.Column} {location.Code}"));
                    if (locations.Limited) output.Append("- 诊断位置候选已截断。\n");
                }
                if (observed.StackFrames is { } frames)
                {
                    foreach (var frame in frames.Items)
                        Field(output, "输出中的异常栈位置", frame.Column is { } column
                            ? FormattableString.Invariant($"{frame.File}:{frame.Line}:{column}")
                            : FormattableString.Invariant($"{frame.File}:{frame.Line}"));
                    if (frames.Limited) output.Append("- 异常栈位置候选已截断。\n");
                }
                Field(output, "资源采样次数", observed.ResourceSamples > 0 ? Number(observed.ResourceSamples) : null);
                foreach (var metric in observed.ResourceMaxima) Field(output, "资源采样最大值 " + Code(metric.Key), Number(metric.Value));
                if (observed.ResourceTimeline is { } timeline)
                {
                    if (timeline.Points.IsEmpty)
                        output.Append("\n没有可用的资源时序采样。\n");
                    else
                    {
                        if (timeline.Limited) output.Append("\n资源时序已降低采样密度。\n");
                        output.Append("\n| 经过时间（毫秒） | 累计 CPU 时间（微秒） | 当前内存（字节） |\n| --- | --- | --- |\n");
                        foreach (var point in timeline.Points)
                            output.Append(FormattableString.Invariant($"| {point.ElapsedMs} | {point.CpuUsageUsec} | {point.MemoryCurrentBytes} |\n"));
                    }
                }
            }
            else
                Field(output, "诊断观测", null);
        }

        return output.ToString();
    }

    private static string? Time(DateTimeOffset? value) => value?.ToString("O", CultureInfo.InvariantCulture);
    private static string? Number(long? value) => value?.ToString(CultureInfo.InvariantCulture);
    private static string? Ratio(WorkspaceCoverageMetric? metric) => metric is not null
        ? Number(metric.Covered) + "/" + Number(metric.Total) : null;
    private static string? Fact(bool? value) => value is true ? "是" : value is false ? "否" : null;

    private static void Field(StringBuilder output, string label, string? value) =>
        output.Append("- ").Append(label).Append(' ').Append(value is null ? "未知" : Code(value)).Append('\n');

    private static string Code(string value)
    {
        var fenceLength = 1;
        var consecutive = 0;
        foreach (var character in value)
        {
            consecutive = character == '`' ? consecutive + 1 : 0;
            fenceLength = Math.Max(fenceLength, consecutive + 1);
        }
        var fence = new string('`', fenceLength);
        return fence + " " + value + " " + fence;
    }
}
