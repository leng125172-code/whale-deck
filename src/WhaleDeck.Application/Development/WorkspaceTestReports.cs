using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json.Serialization;
using System.Xml;
using System.Xml.Linq;

namespace WhaleDeck.Application.Development;

public enum WorkspaceTestFormat { Trx, JUnit, Cobertura, Lcov }
public enum WorkspaceTestReportState { Parsed, Missing, Unsupported, Unreadable, TooLarge, TooComplex, Invalid, NoCases, Inconsistent, NoCoverage }
public enum WorkspaceTestOutcome { Passed, Failed, Error, Skipped, Other }
public sealed record WorkspaceTestCounts(int Passed, int Failed, int Errors, int Skipped, int Other)
{
    public int Total => Passed + Failed + Errors + Skipped + Other;
}
public sealed record WorkspaceTestIssue(int CaseOrdinal, WorkspaceTestOutcome Outcome);
public sealed record WorkspaceTestReport(
    WorkspaceTestFormat Format, WorkspaceTestReportState State, string? ArtifactSha256,
    WorkspaceTestCounts? Counts = null, IReadOnlyList<WorkspaceTestIssue>? Issues = null, bool IssuesTruncated = false)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WorkspaceCoverageCounts? Coverage { get; init; }
}

/// <summary>Reads one run-owned test artifact. Only structural facts are returned, including for failed runs.</summary>
public static class WorkspaceTestReports
{
    public const int MaxArtifactBytes = 16 * 1024 * 1024;
    private const int MaxXmlDepth = 32;
    private const int MaxXmlNodes = 300_000;
    private const int MaxIssues = 100;
    private const int MaxTrxBundleFiles = 64;
    private static ReadOnlySpan<byte> TrxBundleMagic => "WDTRX\u0001"u8;
    private static readonly XNamespace TrxNamespace = "http://microsoft.com/schemas/VisualStudio/TeamTest/2010";

    public static async Task<WorkspaceTestReport> AnalyzeAsync(
        Stream? artifact, WorkspaceTestFormat format, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!Enum.IsDefined(format))
            return new(format, WorkspaceTestReportState.Unsupported, null);
        if (artifact is null)
            return new(format, WorkspaceTestReportState.Missing, null);

        using var content = new MemoryStream();
        var buffer = new byte[32 * 1024];
        try
        {
            while (true)
            {
                // One extra byte distinguishes exact-limit EOF from truncated evidence.
                var count = await artifact.ReadAsync(
                    buffer.AsMemory(0, Math.Min(buffer.Length, MaxArtifactBytes + 1 - (int)content.Length)), cancellationToken);
                if (count == 0) break;
                if (content.Length + count > MaxArtifactBytes)
                    return new(format, WorkspaceTestReportState.TooLarge, null);
                content.Write(buffer, 0, count);
            }
        }
        catch (IOException)
        {
            return new(format, WorkspaceTestReportState.Unreadable, null);
        }

        var bytes = content.GetBuffer();
        var length = (int)content.Length;
        var digest = Convert.ToHexStringLower(SHA256.HashData(bytes.AsSpan(0, length)));
        content.Position = 0;
        if (format == WorkspaceTestFormat.Lcov)
            return WorkspaceCoverageReports.ReadLcov(content, digest, cancellationToken);
        try
        {
            if (format == WorkspaceTestFormat.Trx && bytes.AsSpan(0, length).StartsWith(TrxBundleMagic))
                return AnalyzeTrxBundle(bytes, length, digest, cancellationToken);
            var nodes = 0;
            var root = ReadXml(content, cancellationToken, ref nodes);
            if (root is null) return new(format, WorkspaceTestReportState.TooComplex, digest);
            if (format == WorkspaceTestFormat.Cobertura)
                return WorkspaceCoverageReports.ReadCobertura(root, digest, cancellationToken);
            var observations = new Observations(cancellationToken);
            var consistent = format == WorkspaceTestFormat.Trx
                ? ReadTrx(root, observations, [])
                : ReadJUnit(root, observations);
            return Summarize(format, digest, observations, consistent);
        }
        catch (XmlException)
        {
            return new(format, WorkspaceTestReportState.Invalid, digest);
        }
    }

    private static XElement? ReadXml(Stream content, CancellationToken token, ref int nodes)
    {
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            IgnoreComments = true,
            IgnoreProcessingInstructions = true,
            MaxCharactersInDocument = MaxArtifactBytes
        };
        using (var check = XmlReader.Create(content, settings))
        {
            while (check.Read())
            {
                if (check.NodeType != XmlNodeType.Element) continue;
                token.ThrowIfCancellationRequested();
                nodes += 1 + check.AttributeCount;
                if (check.Depth >= MaxXmlDepth || nodes > MaxXmlNodes)
                    return null;
            }
        }
        content.Position = 0;
        using var reader = XmlReader.Create(content, settings);
        return XDocument.Load(reader).Root!;
    }

    private static WorkspaceTestReport AnalyzeTrxBundle(byte[] bytes, int length, string digest, CancellationToken token)
    {
        const WorkspaceTestFormat format = WorkspaceTestFormat.Trx;
        var offset = TrxBundleMagic.Length;
        var count = ReadBundleSize(bytes, length, ref offset);
        if (count is < 1 or > MaxTrxBundleFiles)
            return new(format, WorkspaceTestReportState.Invalid, digest);
        var observations = new Observations(token);
        var executions = new HashSet<Guid>();
        var consistent = true;
        var emptyMember = false;
        var nodes = 0;
        for (var member = 0; member < count; member++)
        {
            token.ThrowIfCancellationRequested();
            var size = ReadBundleSize(bytes, length, ref offset);
            if (size <= 0 || size > length - offset)
                return new(format, WorkspaceTestReportState.Invalid, digest);
            using var stream = new MemoryStream(bytes, offset, size, writable: false);
            var root = ReadXml(stream, token, ref nodes);
            if (root is null) return new(format, WorkspaceTestReportState.TooComplex, digest);
            var before = observations.Counts.Total;
            consistent &= ReadTrx(root, observations, executions);
            emptyMember |= observations.Counts.Total == before;
            offset += size;
        }
        return offset == length ? Summarize(format, digest, observations, consistent && (!emptyMember || observations.Counts.Total == 0))
            : new(format, WorkspaceTestReportState.Invalid, digest);
    }

    private static int ReadBundleSize(byte[] bytes, int length, ref int offset)
    {
        if (length - offset < sizeof(int)) return -1;
        var size = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(offset, sizeof(int)));
        offset += sizeof(int);
        return size;
    }

    private static WorkspaceTestReport Summarize(WorkspaceTestFormat format, string digest, Observations observations, bool consistent)
    {
        var counts = observations.Counts;
        var state = !consistent || counts.Other > 0 ? WorkspaceTestReportState.Inconsistent
            : counts.Total == 0 ? WorkspaceTestReportState.NoCases : WorkspaceTestReportState.Parsed;
        return new(format, state, digest, counts, observations.Issues.ToArray(), observations.IssuesTruncated);
    }

    private static bool ReadTrx(XElement root, Observations observations, HashSet<Guid> uniqueExecutions)
    {
        if (root.Name != TrxNamespace + "TestRun") throw new XmlException();
        var results = Single(root, TrxNamespace + "Results");
        var summary = Single(root, TrxNamespace + "ResultSummary");
        var counters = summary is null ? null : Single(summary, TrxNamespace + "Counters");
        var resultName = TrxNamespace + "UnitTestResult";
        var before = observations.Counts;
        if (results is not null)
        {
            foreach (var test in results.Elements())
            {
                if (test.Name != resultName ||
                    !Guid.TryParseExact((string?)test.Attribute("executionId"), "D", out var execution) ||
                    execution == Guid.Empty || !uniqueExecutions.Add(execution))
                    throw new XmlException();
                observations.Add((string?)test.Attribute("outcome") switch
                {
                    "Passed" => WorkspaceTestOutcome.Passed,
                    "Failed" => WorkspaceTestOutcome.Failed,
                    "Error" => WorkspaceTestOutcome.Error,
                    "NotExecuted" => WorkspaceTestOutcome.Skipped,
                    _ => WorkspaceTestOutcome.Other
                });
            }
        }

        var after = observations.Counts;
        var counts = new WorkspaceTestCounts(after.Passed - before.Passed, after.Failed - before.Failed,
            after.Errors - before.Errors, after.Skipped - before.Skipped, after.Other - before.Other);
        // Nested TRX rollups require adapter-specific semantics. Do not count them as flat cases.
        return root.Descendants(resultName).Count() == counts.Total && counters is not null &&
            Matches(counters, "total", counts.Total, required: true) &&
            Matches(counters, "passed", counts.Passed, required: true) &&
            Matches(counters, "failed", counts.Failed, required: true) &&
            Matches(counters, "error", counts.Errors) &&
            Matches(counters, "executed", counts.Total - counts.Skipped) &&
            (Matches(counters, "notExecuted", 0) || Matches(counters, "notExecuted", counts.Skipped)) &&
            Matches(counters, "timeout", 0) && Matches(counters, "aborted", 0) &&
            Matches(counters, "inconclusive", 0) && Matches(counters, "notRunnable", 0) &&
            Matches(counters, "passedButRunAborted", 0) && Matches(counters, "disconnected", 0) &&
            Matches(counters, "inProgress", 0) && Matches(counters, "pending", 0) &&
            (string?)summary!.Attribute("outcome") is "Completed" or "Passed" or "Failed";
    }

    private static bool ReadJUnit(XElement root, Observations observations)
    {
        if (root.Name != "testsuite" && root.Name != "testsuites") throw new XmlException();
        var consistent = true;
        VisitSuite(root, observations, ref consistent);
        return consistent && root.Descendants("testcase").Count() == observations.Counts.Total;
    }

    private static void VisitSuite(XElement suite, Observations observations, ref bool consistent)
    {
        var before = observations.Counts;
        foreach (var entry in suite.Elements())
        {
            if (entry.Name == "testsuite")
                VisitSuite(entry, observations, ref consistent);
            else if (entry.Name == "testcase")
                observations.Add(ReadJUnitCase(entry));
        }
        var after = observations.Counts;
        consistent &= Matches(suite, "tests", after.Total - before.Total) &&
            Matches(suite, "failures", after.Failed - before.Failed) &&
            Matches(suite, "errors", after.Errors - before.Errors) &&
            Matches(suite, "skipped", after.Skipped - before.Skipped);
    }

    private static WorkspaceTestOutcome ReadJUnitCase(XElement test)
    {
        if (string.IsNullOrWhiteSpace((string?)test.Attribute("name"))) throw new XmlException();
        var failed = test.Element("failure") is not null;
        var error = test.Element("error") is not null;
        var skipped = test.Element("skipped") is not null;
        var status = (string?)test.Attribute("status");
        var result = (string?)test.Attribute("result");
        skipped |= status == "notrun" || result is "skipped" or "suppressed";
        if ((failed && error) || ((failed || error) && skipped))
            throw new XmlException();
        if (failed) return WorkspaceTestOutcome.Failed;
        if (error) return WorkspaceTestOutcome.Error;
        if (skipped) return WorkspaceTestOutcome.Skipped;
        if (test.Attribute("failure") is not null || test.Attribute("error") is not null ||
            test.Elements().Any(node => node.Name != "system-out" && node.Name != "system-err" && node.Name != "properties"))
            return WorkspaceTestOutcome.Other;
        return (status is null or "run") && (result is null or "completed")
            ? WorkspaceTestOutcome.Passed : WorkspaceTestOutcome.Other;
    }

    private static XElement? Single(XElement parent, XName name)
    {
        var matches = parent.Elements(name).Take(2).ToArray();
        return matches.Length > 1 ? throw new XmlException() : matches.FirstOrDefault();
    }

    private static bool Matches(XElement node, string field, int observed, bool required = false) =>
        node.Attribute(field) is { } attr
            ? int.TryParse(attr.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var count) && count == observed
            : !required;

    private sealed class Observations(CancellationToken cancellationToken)
    {
        private readonly int[] counts = new int[5];
        private int ordinal;
        public WorkspaceTestCounts Counts => new(counts[0], counts[1], counts[2], counts[3], counts[4]);
        public List<WorkspaceTestIssue> Issues { get; } = [];
        public bool IssuesTruncated { get; private set; }

        public void Add(WorkspaceTestOutcome outcome)
        {
            cancellationToken.ThrowIfCancellationRequested();
            counts[(int)outcome]++;
            ordinal++;
            if (outcome is WorkspaceTestOutcome.Passed or WorkspaceTestOutcome.Skipped) return;
            if (Issues.Count < MaxIssues) Issues.Add(new(ordinal, outcome));
            else IssuesTruncated = true;
        }
    }
}
