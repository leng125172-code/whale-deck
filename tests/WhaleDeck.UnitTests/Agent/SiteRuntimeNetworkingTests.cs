using System.Net;
using System.Runtime.CompilerServices;
using System.Runtime.Versioning;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using WhaleDeck.Agent.Services;
using WhaleDeck.Agent.Sites;
using WhaleDeck.Application.Sites;

namespace WhaleDeck.UnitTests.Agent;

public sealed class SiteRuntimeNetworkingTests
{
    private static readonly Guid Site = Guid.Parse("11111111-1111-4111-8111-111111111111");

    [Fact]
    public void OnlyInitialContainerCreationGetsTheColdInstallTimeout()
    {
        if (!OperatingSystem.IsLinux()) return;
        Assert.Equal(TimeSpan.FromSeconds(60), SiteRuntimeProvisioning.CommandTimeout(["create", "--name", "example"]));
        foreach (var verb in new[] { "network", "start", "image", "ps", "inspect" })
            Assert.Equal(TimeSpan.FromSeconds(15), SiteRuntimeProvisioning.CommandTimeout([verb, "create"]));
    }

    [Fact]
    public void RuntimeFailureDoesNotChangeSerializedReceiptsOrIncludeProcessOutput()
    {
        var receipt = new SiteRuntimeProvisionReceipt(Guid.NewGuid(), "site", "hash", "topology", null, null, "Unknown");
        var error = new InvalidOperationException("unexpected command output");
        var diagnostic = new SiteRuntimeCreationFailure("create-container", SiteRuntimeCreationFailure.Classify(error, default), 15000);
        Assert.Equal("Rejected", diagnostic.Kind);
        var failed = receipt with { Failure = diagnostic };
        Assert.Equal(JsonSerializer.Serialize(receipt), JsonSerializer.Serialize(failed));
        Assert.DoesNotContain("Failure", JsonSerializer.Serialize(failed), StringComparison.Ordinal);
        Assert.DoesNotContain(error.Message, JsonSerializer.Serialize(diagnostic), StringComparison.Ordinal);
        Assert.Equal("Timeout", SiteRuntimeCreationFailure.Classify(new OperationCanceledException(), default));
        Assert.Equal("Cancelled", SiteRuntimeCreationFailure.Classify(new OperationCanceledException(), new CancellationToken(true)));
    }

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("127.0.0.2")]
    [InlineData("::1")]
    [InlineData("0.0.0.0")]
    [InlineData("::")]
    public void ProbesUseOnlyExplicitLocalAddressesAndWildcardsChooseLoopback(string address)
    {
        var binding = new SiteListener(address, 18080);
        SiteHostPortGuard.RequireLocalBindings(Plan(binding), []);
        var probe = SiteHostHttpProbe.ProbeAddress(binding, []);
        Assert.True(IPAddress.IsLoopback(probe));
    }

    [Fact]
    public void RemoteAddressesCannotBecomeHostHttpProbeTargets()
    {
        var binding = new SiteListener("192.0.2.81", 18080);
        Assert.Throws<InvalidOperationException>(() => SiteHostPortGuard.RequireLocalBindings(Plan(binding), []));
        Assert.Throws<InvalidOperationException>(() => SiteHostHttpProbe.ProbeAddress(binding, []));
        var local = new[] { IPAddress.Parse(binding.Address) };
        SiteHostPortGuard.RequireLocalBindings(Plan(binding), local);
        Assert.Equal(local[0], SiteHostHttpProbe.ProbeAddress(binding, local));
    }

    [Theory]
    [InlineData("127.0.0.1", "0.0.0.0")]
    [InlineData("0.0.0.0", "127.0.0.1")]
    [InlineData("::1", "::")]
    [InlineData("127.0.0.1", "::")]
    [InlineData("127.0.0.1", "0:0:0:0:0:0:0:0")]
    public void ProtectedWildcardAndPotentialDualStackSocketsCannotBeShadowed(string wanted, string reserved) =>
        Assert.Throws<InvalidOperationException>(() => SiteHostPortGuard.RequireNoOverlap(
            Plan(new(wanted, 18080)), [new(reserved, 18080)]));

    [Fact]
    public void DistinctSpecificAddressesAndDifferentPortsDoNotConflict()
    {
        var plan = Plan(new("127.0.0.1", 18080));
        SiteHostPortGuard.RequireNoOverlap(plan, [new("127.0.0.2", 18080), new("0.0.0.0", 18081)]);
    }

    [Fact]
    public void ExactDockerPortMappingsCannotBeReplacedByAdditionalOrWildcardBindings()
    {
        var plan = Plan(new("127.0.0.1", 18080));
        var bridge = SiteRuntimeBridge.Create(Guid.NewGuid(), new('a', 64), plan);
        using var exact = JsonDocument.Parse("{\"20000/tcp\":[{\"HostIp\":\"127.0.0.1\",\"HostPort\":\"18080\"}]}");
        Assert.True(bridge.MatchesPorts(exact.RootElement));
        using var wildcard = JsonDocument.Parse("{\"20000/tcp\":[{\"HostIp\":\"0.0.0.0\",\"HostPort\":\"18080\"}]}");
        Assert.False(bridge.MatchesPorts(wildcard.RootElement));
        using var extra = JsonDocument.Parse("{\"20000/tcp\":[{\"HostIp\":\"127.0.0.1\",\"HostPort\":\"18080\"}],\"19999/tcp\":[]}");
        Assert.False(bridge.MatchesPorts(extra.RootElement));
        using var actual = JsonDocument.Parse("{\"20000/tcp\":[{\"HostIp\":\"127.0.0.1\",\"HostPort\":\"18080\"}],\"80/tcp\":null}");
        Assert.True(bridge.MatchesPorts(actual.RootElement, ignoreUnpublished: true));
        using var discarded = JsonDocument.Parse("{\"20000/tcp\":null,\"80/tcp\":null}");
        Assert.False(bridge.MatchesPorts(discarded.RootElement, ignoreUnpublished: true));
    }

    [Fact]
    public void TheOwnedBridgeMustNotContainAnotherContainerOrAReplacedEndpoint()
    {
        using var owned = JsonDocument.Parse("{\"owned\":{}}");
        using var foreign = JsonDocument.Parse("{\"foreign\":{}}");
        using var shared = JsonDocument.Parse("{\"owned\":{},\"foreign\":{}}");
        Assert.True(SiteRuntimeBridge.HasOnlyOwnedEndpoint(owned.RootElement, "owned"));
        Assert.False(SiteRuntimeBridge.HasOnlyOwnedEndpoint(foreign.RootElement, "owned"));
        Assert.False(SiteRuntimeBridge.HasOnlyOwnedEndpoint(shared.RootElement, "owned"));
    }

    [Fact]
    public void DynamicHostPortsUseActualAllocationAndStoppedExplicitBindingsStayReserved()
    {
        using var ports = JsonDocument.Parse("""
            {"configured":{"80/tcp":[{"HostIp":"127.0.0.1","HostPort":""}],"81/tcp":[{"HostIp":"127.0.0.2","HostPort":"18081"}]},
             "actual":{"80/tcp":[{"HostIp":"127.0.0.1","HostPort":"18080"}],"82/tcp":null,"83/tcp":[{"HostIp":"::","HostPort":""}]}}
            """);
        Assert.Equal([new SiteListener("127.0.0.2", 18081), new SiteListener("127.0.0.1", 18080)], SiteHostPortGuard.ReservedBindings(ports.RootElement));
        Assert.Throws<InvalidOperationException>(() => SiteHostPortGuard.RequireNoOverlap(Plan(new("127.0.0.1", 18080)), SiteHostPortGuard.ReservedBindings(ports.RootElement)));
    }

    [Fact]
    public void RangedAndWildcardDockerAllocationsAreReservedWithoutGuessingADynamicPort()
    {
        using var ports = JsonDocument.Parse("""
            {"configured":{"80/tcp":[{"HostIp":"","HostPort":"18080-18082"}]},"actual":null}
            """);
        var bindings = SiteHostPortGuard.ReservedBindings(ports.RootElement);
        Assert.Equal(6, bindings.Length);
        Assert.Throws<InvalidOperationException>(() => SiteHostPortGuard.RequireNoOverlap(Plan(new("::1", 18081)), bindings));
    }

    [Theory]
    [InlineData("0")]
    [InlineData("65536")]
    [InlineData("80-no")]
    [InlineData("1-65535")]
    [InlineData("90-80")]
    [InlineData("-1")]
    public void MalformedOrUnboundedDockerPortRangesFailClosed(string value)
    {
        using var ports = JsonDocument.Parse(JsonSerializer.Serialize(new
        {
            configured = new Dictionary<string, object> { ["80/tcp"] = new[] { new { HostIp = "127.0.0.1", HostPort = value } } }, actual = (object?)null
        }));
        Assert.Throws<InvalidOperationException>(() => SiteHostPortGuard.ReservedBindings(ports.RootElement));
    }

    [Theory]
    [InlineData("bad network")]
    [InlineData("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
    [InlineData("")]
    public void ABridgeRequiresAnExactDockerIdentity(string networkId) =>
        Assert.Throws<ArgumentException>(() => SiteRuntimeBridge.Create(Guid.NewGuid(), networkId, Plan(new("127.0.0.1", 18080))));

    [Fact]
    [SupportedOSPlatform("linux")]
    public void DockerMountCsvPreservesCommaQuoteUnicodeAndWhitespaceInTheRegisteredRoot() =>
        Assert.Equal("\"src=/data/site, 静态\"\"root\"", SiteRuntimeProvisioning.Csv("src=/data/site, 静态\"root"));

    [Fact]
    [SupportedOSPlatform("linux")]
    public async Task DeniedOrCancelledAuthorizationNeverCreatesAProvisioningIntent()
    {
        using var fixture = new Fixture();
        var manager = fixture.Manager();
        var plan = Plan(new("127.0.0.1", 18080));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => manager.CreateAsync(Guid.NewGuid(), plan, [],
            _ => throw new UnauthorizedAccessException(), default));
        using var cancel = new CancellationTokenSource(); cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => manager.CreateAsync(Guid.NewGuid(), plan, [],
            _ => Task.CompletedTask, cancel.Token));
        Assert.False(File.Exists(Path.Combine(fixture.Root, "runtime-intent.json")));
        Assert.False(File.Exists(Path.Combine(fixture.Root, "current.conf")));
        Assert.Equal("Absent", (await manager.ObserveAsync(plan, default)).Outcome);
    }

    [Fact]
    [SupportedOSPlatform("linux")]
    public async Task AnUnresolvedCreationSurvivesAReconstructedManagerAndFencesEveryRetry()
    {
        using var fixture = new Fixture();
        var files = new SitePublicationFiles(fixture.Root);
        var operation = Guid.NewGuid();
        files.WriteJson("runtime-intent.json", new SiteRuntimeProvisionReceipt(operation, "qa.site", new('a', 64), new('b', 64), null, null, "Prepared"));
        var manager = fixture.Manager();
        var plan = Plan(new("127.0.0.1", 18080));
        var before = File.ReadAllBytes(Path.Combine(fixture.Root, "runtime-intent.json"));
        var result = await manager.ObserveAsync(plan, default);
        Assert.True(result.HasUnresolvedIntent);
        Assert.Equal("Unknown", result.Outcome);
        await Assert.ThrowsAsync<InvalidOperationException>(() => manager.CreateAsync(operation, plan, [], _ => Task.CompletedTask, default));
        await Assert.ThrowsAsync<InvalidOperationException>(() => manager.CreateAsync(Guid.NewGuid(), plan, [], _ => Task.CompletedTask, default));
        Assert.Equal(before, File.ReadAllBytes(Path.Combine(fixture.Root, "runtime-intent.json")));
    }

    [Fact]
    [SupportedOSPlatform("linux")]
    public void RuntimeCreationRequiresAnExplicitCreateActionAndThePrivateRootOwner()
    {
        using var fixture = new Fixture();
        Assert.Throws<InvalidOperationException>(() => fixture.Manager(createAllowed: false));
        Assert.Throws<ArgumentException>(() => fixture.Manager(user: "0:0"));
        Assert.Throws<ArgumentException>(() => fixture.Manager(user: "123456789:1000"));
        Assert.Contains("--managed-runtime", SiteRuntimeProvisioning.EmbeddedBridgeScript(), StringComparison.Ordinal);
    }

    private static StaticSiteRuntimePlan Plan(SiteListener listener) => StaticSiteRuntimePlan.Create(
        StaticSiteConfiguration.Create([new(Site, [listener], ["one.example"])], []));
    private static string SourceDirectory([CallerFilePath] string path = "") => Path.GetDirectoryName(path)!;

    [SupportedOSPlatform("linux")]
    private sealed class Fixture : IDisposable
    {
        internal string Root { get; } = Path.Combine(SourceDirectory(), "site-network." + Guid.NewGuid().ToString("N"));
        internal Fixture() => Directory.CreateDirectory(Root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        internal SiteRuntimeProvisioning Manager(bool createAllowed = true, string? user = null)
        {
            var path = Path.Combine(Root, "registry.json");
            File.WriteAllText(path, JsonSerializer.Serialize(new[] { new RegisteredResource("qa.site", "SiteHost", "qa-site", "ControlPlane", Root,
                createAllowed ? ["site-runtime-create", "site-publish"] : ["site-publish"]) }));
            var registry = new ResourceRegistry(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Agent:ResourceRegistryFile"] = path, ["Agent:RequireResourceRegistry"] = "true"
            }).Build());
            return new(new BoundedProcessRunner(), registry, "qa.site", "sha256:" + new string('f', 64),
                user ?? SitePublicationFiles.EffectiveUserId.ToString(System.Globalization.CultureInfo.InvariantCulture) + ":1000");
        }
        public void Dispose() => Directory.Delete(Root, recursive: true);
    }
}
