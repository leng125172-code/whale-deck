using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.Versioning;
using System.Text.Json;
using WhaleDeck.Agent.Services;
using WhaleDeck.Agent.Sites;
using WhaleDeck.Application.Sites;

namespace WhaleDeck.UnitTests.Agent;

[SupportedOSPlatform("linux")]
public sealed class SiteRuntimeResumeTests
{
    [Fact]
    public async Task RevokedAuthorityCannotPublishAnIntentOrStartAnAttempt()
    {
        using var fixture = new Fixture();
        var before = fixture.Snapshot();
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => fixture.Manager.ResumeStoppedAsync(Plan(), Allocation(), [],
            _ => throw new UnauthorizedAccessException(), default));
        Assert.Equal(before, fixture.Snapshot());
    }

    [Fact]
    public async Task CancelledConfirmationCannotPublishAnIntent()
    {
        using var fixture = new Fixture();
        using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
        var before = fixture.Snapshot();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => fixture.Manager.ResumeStoppedAsync(Plan(), Allocation(), [],
            _ => Task.CompletedTask, cancelled.Token));
        Assert.Equal(before, fixture.Snapshot());
    }

    [Fact]
    public async Task MissingAttemptIsObservedWithoutCreatingItAndCannotBeConfirmed()
    {
        using var fixture = new Fixture();
        var before = fixture.Snapshot();
        var observed = await fixture.Manager.ObserveResumeAsync(Plan(), Allocation(), _ => Task.CompletedTask, default);
        Assert.Equal("NoRecord", observed.Outcome); Assert.Null(observed.Receipt);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Manager.ConfirmResumeAsync(Plan(), Allocation(),
            _ => Task.CompletedTask, default));
        Assert.Equal("SITE_RUNTIME_RESUME_NOT_ATTEMPTED", error.Message);
        Assert.Equal(before, fixture.Snapshot());
    }

    [Fact]
    public void PreparedResumeFencesNormalPublicationLocksButExplicitInspectionKeepsTheIntent()
    {
        using var fixture = new Fixture();
        fixture.Files.Write("resume-intent.json", "{}");
        var before = fixture.Snapshot();
        var error = Assert.Throws<InvalidOperationException>(() => fixture.Files.Lock(existingOnly: true));
        Assert.Equal("SITE_RUNTIME_RESUME_UNRESOLVED", error.Message);
        using (fixture.Files.Lock(existingOnly: true, allowResumeIntent: true)) Assert.True(fixture.Files.Exists("resume-intent.json"));
        Assert.Equal(before, fixture.Snapshot());
    }

    [Fact]
    public void ADirectoryCannotMasqueradeAsAnAbsentResumeIntent()
    {
        using var fixture = new Fixture();
        Directory.CreateDirectory(Path.Combine(fixture.Root, "resume-intent.json"), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        Assert.Throws<InvalidOperationException>(() => fixture.Files.Lock(existingOnly: true));
    }

    [Fact]
    public void ResumeHistoryCapacityDoesNotEvictExistingReceiptsOrAuthorizeAnAttempt()
    {
        using var fixture = new Fixture(); fixture.Files.PrepareResumeReceipts();
        var directory = Path.Combine(fixture.Root, "resume-receipts");
        for (var index = 0; index < 1024; index++) File.WriteAllText(Path.Combine(directory, index.ToString(CultureInfo.InvariantCulture) + ".json"), "owned fixture");
        var error = Assert.Throws<InvalidOperationException>(() => fixture.Files.PrepareResumeReceipts());
        Assert.Equal("SITE_RUNTIME_RESUME_RETENTION_REQUIRED", error.Message);
        Assert.Equal(1024, Directory.GetFiles(directory).Length);
        Assert.False(fixture.Files.Exists("resume-intent.json"));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public async Task UnversionedOrFutureResumeRecordsRemainFenced(int schema)
    {
        using var fixture = new Fixture();
        fixture.Files.WriteJson("resume-intent.json", new SiteRuntimeResumeReceipt(schema, Plan(), new('e', 64), "Prepared"));
        var before = fixture.Snapshot();
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Manager.ObserveResumeAsync(Plan(), Allocation(),
            _ => Task.CompletedTask, default));
        Assert.Equal("SITE_RUNTIME_RESUME_RECORD_CHANGED", error.Message);
        Assert.Equal(before, fixture.Snapshot());
    }

    [Fact]
    public void ReestablishingReceiptDirectoryDurabilityDoesNotRewriteRecords()
    {
        using var fixture = new Fixture(); fixture.Files.PrepareResumeReceipts();
        fixture.Files.Write("resume-receipts/" + new string('f', 64) + ".json", "owned fixture");
        var before = fixture.Snapshot();
        fixture.Files.SyncResumeReceipts(); fixture.Files.SyncResumeReceipts();
        Assert.Equal(before, fixture.Snapshot());
    }

    private static SiteRuntimeResumePlan Plan() => new(Guid.Parse("11111111-1111-4111-8111-111111111111"), new('a', 64), new('b', 64), new('c', 64), new('d', 64));
    private static StaticSiteRuntimePlan Allocation() => StaticSiteRuntimePlan.CreateAllocated(StaticSiteConfiguration.Create([], []), [new("127.0.0.1", 19087)]);
    private static string SourceDirectory([CallerFilePath] string path = "") => Path.GetDirectoryName(path)!;

    private sealed class Fixture : IDisposable
    {
        internal string Root { get; } = Path.Combine(SourceDirectory(), "site-resume." + Guid.NewGuid().ToString("N"));
        internal SitePublicationFiles Files { get; }
        internal SiteRuntimeProvisioning Manager { get; }
        internal Fixture()
        {
            Directory.CreateDirectory(Root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            Files = new(Root);
            using (Files.Lock()) { }
            using var resources = JsonDocument.Parse(JsonSerializer.Serialize(new[]
                { new RegisteredResource("whaledeck.sites", "SiteHost", "owned-test-site", "ControlPlane", Root, ["site-runtime-create", "site-publish"]) }));
            Manager = new(new BoundedProcessRunner(), new ResourceRegistry(resources.RootElement), "whaledeck.sites", "sha256:" + new string('e', 64),
                SitePublicationFiles.EffectiveUserId.ToString(CultureInfo.InvariantCulture) + ":1000", existingOnly: true);
        }
        internal string Snapshot() => string.Join('\n', Directory.EnumerateFiles(Root, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal)
            .Select(path => Path.GetRelativePath(Root, path) + ":" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path)))));
        public void Dispose() => Directory.Delete(Root, recursive: true);
    }
}
