using System.Runtime.Versioning;
using System.Runtime.CompilerServices;
using WhaleDeck.Agent.Sites;
using WhaleDeck.Application.Sites;

namespace WhaleDeck.UnitTests.Agent;

[SupportedOSPlatform("linux")]
public sealed class StaticSitePublicationTests
{
    private static readonly Guid Site = Guid.Parse("11111111-1111-4111-8111-111111111111");
    private static readonly string Bootstrap = new('0', 64);

    [Fact]
    public async Task PublicationReplaysItsOriginalReceiptAfterLaterChangesWithoutRepeatingNativeWork()
    {
        using var fixture = new Fixture();
        var operation = Guid.NewGuid();
        var first = await fixture.Publish(operation);
        Assert.Equal("Applied", first.Outcome);
        Assert.False(File.Exists(Path.Combine(fixture.Root, "pending.json")));
        var secondPlan = Plan("two.example", fixture.Plan);
        var second = await fixture.Engine.PublishAsync(Guid.NewGuid(), first.TargetGeneration, secondPlan, Allow, default);
        var count = fixture.Runtime.Reloads;
        Assert.Equal(first, await fixture.Publish(operation));
        Assert.Equal(count, fixture.Runtime.Reloads);
        Assert.Equal(second.TargetGeneration, (await fixture.Engine.ObserveAsync(default)).CurrentGeneration);
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Engine.PublishAsync(operation,
            Bootstrap, secondPlan, Allow, default));
    }

    [Fact]
    public async Task ValidationFailureAndLateAuthorizationCancellationDoNotChangeLiveFiles()
    {
        using var fixture = new Fixture();
        var original = File.ReadAllText(Path.Combine(fixture.Root, "current.conf"));
        fixture.Runtime.RejectValidation = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Publish(Guid.NewGuid()));
        fixture.Runtime.RejectValidation = false;
        var calls = 0;
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => fixture.Engine.PublishAsync(Guid.NewGuid(), Bootstrap,
            fixture.Plan, _ => ++calls == 2 ? throw new UnauthorizedAccessException() : Task.CompletedTask, default));
        using var cancel = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => fixture.Engine.PublishAsync(Guid.NewGuid(), Bootstrap,
            fixture.Plan, _ => { cancel.Cancel(); return Task.CompletedTask; }, cancel.Token));
        Assert.Equal(original, File.ReadAllText(Path.Combine(fixture.Root, "current.conf")));
        Assert.False(File.Exists(Path.Combine(fixture.Root, "pending.json")));
        Assert.Equal(0, fixture.Runtime.Reloads);
    }

    [Fact]
    public async Task ReloadFailureRestoresThePreviousConfigurationAndKeepsBothGenerations()
    {
        using var fixture = new Fixture();
        var first = await fixture.Publish(Guid.NewGuid());
        var next = Plan("two.example", fixture.Plan);
        fixture.Runtime.FailNextReload = true;
        var receipt = await fixture.Engine.PublishAsync(Guid.NewGuid(), first.TargetGeneration, next, Allow, default);
        Assert.Equal("Restored", receipt.Outcome);
        Assert.Equal(first.TargetGeneration, fixture.Runtime.Loaded);
        Assert.True(Directory.Exists(Path.Combine(fixture.Root, "generations", next.Generation)));
        Assert.False((await fixture.Engine.ObserveAsync(default)).HasUnresolvedIntent);
    }

    [Fact]
    public async Task UnconfirmedRestorationFencesRetriesAndObservationNeverRepeatsReload()
    {
        using var fixture = new Fixture();
        fixture.Runtime.FailEveryReload = true;
        var operation = Guid.NewGuid();
        var receipt = await fixture.Publish(operation);
        Assert.Equal("Unknown", receipt.Outcome);
        var reloads = fixture.Runtime.Reloads;
        var restarted = new StaticSitePublication(fixture.Root, fixture.Runtime);
        var observed = await restarted.ObserveAsync(default);
        Assert.True(observed.HasUnresolvedIntent);
        Assert.Equal("Previous", observed.RuntimeMatch);
        await Assert.ThrowsAsync<InvalidOperationException>(() => restarted.PublishAsync(operation, Bootstrap, fixture.Plan, Allow, default));
        Assert.Equal(reloads, fixture.Runtime.Reloads);
    }

    [Fact]
    public async Task RuntimeFailureKeepsOnlyAFixedDiagnosticCodeInTheDurableReceipt()
    {
        using var fixture = new Fixture();
        fixture.Runtime.FailNextReload = true;
        fixture.Runtime.FailureMessage = "synthetic-cookie=private; http://synthetic-private-url/path";
        var receipt = await fixture.Publish(Guid.NewGuid());
        Assert.Equal("Restored", receipt.Outcome);
        Assert.Equal("SITE_PUBLICATION_RUNTIME_FAILED", receipt.FailureCode);
        var saved = File.ReadAllText(Path.Combine(fixture.Root, "receipts", receipt.OperationId.ToString("N") + ".json"));
        Assert.DoesNotContain("synthetic-cookie", saved, StringComparison.Ordinal);
        Assert.DoesNotContain("synthetic-private-url", saved, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ReceiptPersistenceFailureDoesNotRestoreOrRewriteAnAppliedResult()
    {
        using var fixture = new Fixture();
        var operation = Guid.NewGuid();
        fixture.Runtime.OnVerify = generation =>
        {
            if (generation == fixture.Plan.Generation)
                File.CreateSymbolicLink(Path.Combine(fixture.Root, "receipts", operation.ToString("N") + ".json"), "missing");
        };
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Publish(operation));
        Assert.Equal(fixture.Plan.Generation, fixture.Runtime.Loaded);
        Assert.Equal(1, fixture.Runtime.Reloads);
        Assert.True(File.Exists(Path.Combine(fixture.Root, "pending.json")));
        fixture.Runtime.OnVerify = null;
        Assert.Equal("Target", (await fixture.Engine.ObserveAsync(default)).RuntimeMatch);
    }

    [Fact]
    public async Task SameOperationConcurrentCallsIssueOnlyOneReloadAndStaleWritesAreRejected()
    {
        using var fixture = new Fixture();
        var operation = Guid.NewGuid();
        var receipts = await Task.WhenAll(fixture.Publish(operation), fixture.Publish(operation));
        Assert.Equal(receipts[0], receipts[1]);
        Assert.Equal(1, fixture.Runtime.Reloads);
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Publish(Guid.NewGuid()));
    }

    [Fact]
    public async Task ArtifactTamperingAndRuntimeReplacementAreRejected()
    {
        using var fixture = new Fixture();
        var first = await fixture.Publish(Guid.NewGuid());
        File.WriteAllText(Path.Combine(fixture.Root, "generations", first.TargetGeneration, "sites.conf"), "changed");
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Engine.ObserveAsync(default));
        var replacement = new Runtime(fixture.Root, fixture.Plan.TopologySha256) { InstanceId = new('b', 64) };
        Assert.Throws<InvalidOperationException>(() => new StaticSitePublication(fixture.Root, replacement));
    }

    [Fact]
    public void PrivateStateRefusesSymlinksAndWritableAncestors()
    {
        using var fixture = new Fixture();
        var alias = Path.Combine(fixture.Root, "alias");
        Directory.CreateSymbolicLink(alias, fixture.Root);
        Assert.Throws<InvalidOperationException>(() => new StaticSitePublication(alias, fixture.Runtime));
        File.SetUnixFileMode(fixture.Root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupWrite);
        Assert.Throws<InvalidOperationException>(() => new StaticSitePublication(fixture.Root, fixture.Runtime));
        File.SetUnixFileMode(fixture.Root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        File.CreateSymbolicLink(Path.Combine(fixture.Root, "pending.json"), "missing");
        Assert.Throws<InvalidOperationException>(() => new SitePublicationFiles(fixture.Root).Exists("pending.json"));
    }

    private static Task Allow(CancellationToken token) { token.ThrowIfCancellationRequested(); return Task.CompletedTask; }
    private static StaticSiteRuntimePlan Plan(string name, StaticSiteRuntimePlan? allocated = null) => StaticSiteRuntimePlan.Create(
        StaticSiteConfiguration.Create([new(Site, [new("127.0.0.1", 18080)], [name])], []), allocated);

    private static string SourceDirectory([CallerFilePath] string path = "") => Path.GetDirectoryName(path)!;

    private sealed class Fixture : IDisposable
    {
        internal string Root { get; } = Path.Combine(SourceDirectory(), "site-publication." + Guid.NewGuid().ToString("N"));
        internal StaticSiteRuntimePlan Plan { get; } = StaticSitePublicationTests.Plan("one.example");
        internal Runtime Runtime { get; }
        internal StaticSitePublication Engine { get; }
        internal Fixture()
        {
            Directory.CreateDirectory(Root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            StaticSitePublication.Initialize(Root, Plan.TopologySha256);
            Runtime = new(Root, Plan.TopologySha256);
            Engine = new(Root, Runtime);
        }
        internal Task<SitePublicationReceipt> Publish(Guid operation) => Engine.PublishAsync(operation, Bootstrap, Plan, Allow, default);
        public void Dispose() => Directory.Delete(Root, recursive: true);
    }

    private sealed class Runtime(string root, string topology) : IStaticSitePublicationRuntime
    {
        public string InstanceId { get; init; } = new('a', 64);
        public string TopologySha256 => topology;
        internal string Loaded { get; private set; } = Bootstrap;
        internal int Reloads { get; private set; }
        internal bool RejectValidation { get; set; }
        internal bool FailNextReload { get; set; }
        internal bool FailEveryReload { get; set; }
        internal string? FailureMessage { get; set; }
        internal Action<string>? OnVerify { get; set; }
        public Task CheckIdentityAsync(CancellationToken cancellationToken) => Allow(cancellationToken);
        public Task ValidateAsync(string generation, CancellationToken cancellationToken) =>
            RejectValidation ? throw new InvalidOperationException() : Allow(cancellationToken);
        public Task ReloadAsync(CancellationToken cancellationToken)
        {
            Reloads++;
            if (FailEveryReload || FailNextReload) { FailNextReload = false; throw new InvalidOperationException(FailureMessage); }
            Loaded = File.ReadAllText(Path.Combine(root, "current.conf")).Split("X-WhaleDeck-Site-Generation ")[1].Split(' ')[0];
            return Allow(cancellationToken);
        }
        public Task VerifyAsync(string generation, IReadOnlyList<SiteRuntimeProbe> probes, CancellationToken cancellationToken)
        {
            if (Loaded != generation) throw new InvalidOperationException();
            OnVerify?.Invoke(generation);
            return Allow(cancellationToken);
        }
    }
}
