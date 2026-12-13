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

    [Fact]
    public async Task DiscardCreatesAPermanentReceiptWithoutPublishingAndFencesTheDelayedOriginalCall()
    {
        using var fixture = new Fixture(); var operation = Guid.NewGuid();
        Assert.Equal("Unregistered", (await fixture.Engine.InspectOperationAsync(operation, Bootstrap, fixture.Plan, default)).State);
        var before = File.ReadAllText(Path.Combine(fixture.Root, "state.json"));
        var discarded = await fixture.Engine.DiscardUnstartedAsync(operation, Bootstrap, fixture.Plan, Allow, default);
        Assert.Equal("Restored", discarded.Outcome); Assert.Equal("SITE_PUBLICATION_DISCARDED", discarded.FailureCode);
        Assert.Equal(discarded, await fixture.Publish(operation));
        Assert.Equal(discarded, (await fixture.Engine.InspectOperationAsync(operation, Bootstrap, fixture.Plan, default)).Receipt);
        Assert.Equal(discarded, await fixture.Engine.DiscardUnstartedAsync(operation, Bootstrap, fixture.Plan, Allow, default));
        Assert.Equal(0, fixture.Runtime.Reloads); Assert.Equal(before, File.ReadAllText(Path.Combine(fixture.Root, "state.json")));
        Assert.False(File.Exists(Path.Combine(fixture.Root, "pending.json")));
    }

    [Fact]
    public async Task UnknownCanOnlyBeSettledAsItsExactCurrentlyObservedOutcomeWithoutAnotherReload()
    {
        using var fixture = new Fixture(); fixture.Runtime.FailEveryReload = true; var operation = Guid.NewGuid();
        await fixture.Publish(operation); var reloads = fixture.Runtime.Reloads;
        var observation = await fixture.Engine.InspectOperationAsync(operation, Bootstrap, fixture.Plan, default);
        Assert.Equal("Pending", observation.State); Assert.Equal("Previous", observation.RuntimeMatch); Assert.Null(observation.Receipt);
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Engine.InspectOperationAsync(Guid.NewGuid(), Bootstrap, fixture.Plan, default));
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Engine.ConfirmObservedAsync(operation, Bootstrap, fixture.Plan, "Applied", Allow, default));
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Engine.DiscardUnstartedAsync(operation, Bootstrap, fixture.Plan, Allow, default));
        var settled = await fixture.Engine.ConfirmObservedAsync(operation, Bootstrap, fixture.Plan, "Restored", Allow, default);
        Assert.Equal("Restored", settled.Outcome); Assert.Equal(reloads, fixture.Runtime.Reloads);
        Assert.Equal(settled, await fixture.Publish(operation));
        Assert.Equal(settled, await fixture.Engine.ConfirmObservedAsync(operation, Bootstrap, fixture.Plan, "Restored", Allow, default));
        Assert.False((await fixture.Engine.ObserveAsync(default)).HasUnresolvedIntent);
    }

    [Fact]
    public async Task LateAuthorityLossKeepsPendingEvidenceAndDoesNotCreateADiscardReceipt()
    {
        using var fixture = new Fixture(); fixture.Runtime.FailEveryReload = true; var operation = Guid.NewGuid();
        await fixture.Publish(operation); var before = File.ReadAllText(Path.Combine(fixture.Root, "pending.json")); var checks = 0;
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => fixture.Engine.ConfirmObservedAsync(operation, Bootstrap, fixture.Plan,
            "Restored", _ => ++checks == 2 ? throw new UnauthorizedAccessException() : Task.CompletedTask, default));
        Assert.Equal(2, checks); Assert.Equal(before, File.ReadAllText(Path.Combine(fixture.Root, "pending.json")));
        Assert.False(File.Exists(Path.Combine(fixture.Root, "receipts", operation.ToString("N") + ".json")));
        using var idle = new Fixture(); checks = 0; var discarded = Guid.NewGuid();
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => idle.Engine.DiscardUnstartedAsync(discarded, Bootstrap, idle.Plan,
            _ => ++checks == 2 ? throw new UnauthorizedAccessException() : Task.CompletedTask, default));
        Assert.Equal(2, checks); Assert.False(File.Exists(Path.Combine(idle.Root, "receipts", discarded.ToString("N") + ".json")));
    }

    [Fact]
    public async Task AReceiptPersistedBeforeStateFailureIsNeverRewrittenOrReinterpretedDuringRecovery()
    {
        using var fixture = new Fixture(); var operation = Guid.NewGuid(); var statePath = Path.Combine(fixture.Root, "state.json");
        var before = File.ReadAllText(statePath);
        fixture.Runtime.OnVerify = generation =>
        {
            if (generation != fixture.Plan.Generation) return;
            File.Delete(statePath); File.CreateSymbolicLink(statePath, "missing");
        };
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Publish(operation)); fixture.Runtime.OnVerify = null;
        var receiptPath = Path.Combine(fixture.Root, "receipts", operation.ToString("N") + ".json");
        var receipt = File.ReadAllBytes(receiptPath); var modified = File.GetLastWriteTimeUtc(receiptPath);
        // Fixture repairs the deliberately broken private state entry. Production recovery never follows that alias.
        File.Delete(statePath); File.WriteAllText(statePath, before); File.SetUnixFileMode(statePath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        var inspected = await fixture.Engine.InspectOperationAsync(operation, Bootstrap, fixture.Plan, default);
        Assert.Equal("PendingReceipt", inspected.State); Assert.Equal("Target", inspected.RuntimeMatch);
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Engine.DiscardUnstartedAsync(operation, Bootstrap, fixture.Plan, Allow, default));
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Engine.ConfirmObservedAsync(operation, Bootstrap, fixture.Plan, "Restored", Allow, default));
        var settled = await fixture.Engine.ConfirmObservedAsync(operation, Bootstrap, fixture.Plan, "Applied", Allow, default);
        Assert.Equal(inspected.Receipt, settled); Assert.Equal(receipt, File.ReadAllBytes(receiptPath)); Assert.Equal(modified, File.GetLastWriteTimeUtc(receiptPath));
        Assert.Equal(1, fixture.Runtime.Reloads); Assert.False(File.Exists(Path.Combine(fixture.Root, "pending.json")));
        Assert.Equal("Settled", (await fixture.Engine.InspectOperationAsync(operation, Bootstrap, fixture.Plan, default)).State);
    }

    [Fact]
    public async Task SettledReceiptsRemainHistoricalAndCannotBeFlippedByDiscardOrAConflictingRecoveryDecision()
    {
        using var fixture = new Fixture(); var operation = Guid.NewGuid(); var first = await fixture.Publish(operation);
        var second = Plan("next.example", fixture.Plan); await fixture.Engine.PublishAsync(Guid.NewGuid(), first.TargetGeneration, second, Allow, default);
        var reloads = fixture.Runtime.Reloads;
        Assert.Equal(first, await fixture.Engine.DiscardUnstartedAsync(operation, Bootstrap, fixture.Plan, Allow, default));
        Assert.Equal(first, (await fixture.Engine.InspectOperationAsync(operation, Bootstrap, fixture.Plan, default)).Receipt);
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Engine.ConfirmObservedAsync(operation, Bootstrap, fixture.Plan, "Restored", Allow, default));
        Assert.Equal(second.Generation, (await fixture.Engine.ObserveAsync(default)).CurrentGeneration); Assert.Equal(reloads, fixture.Runtime.Reloads);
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
