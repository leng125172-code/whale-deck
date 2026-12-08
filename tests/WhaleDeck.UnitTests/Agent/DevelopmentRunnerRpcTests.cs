using System.Globalization;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Google.Protobuf;
using Grpc.Core;
using Grpc.Net.Client;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using WhaleDeck.Agent.Services;
using WhaleDeck.Application.Development;
using WhaleDeck.Application.Models;
using WhaleDeck.Contracts;
using WhaleDeck.Contracts.Agent.V1;
using WhaleDeck.Infrastructure.Agent;

namespace WhaleDeck.UnitTests.Agent;

public sealed class DevelopmentRunnerRpcTests
{
    private static readonly TerminalActor Actor = new("workspace-owner", null, [], new string('a', 64), "trace", null);
    private static readonly WorkspaceEnvironment Environment = new(1,
        [new("node", "22", "registry.example/node@sha256:" + new string('b', 64))]);
    private static readonly string EnvironmentJson = DevelopmentWorkspaces.EncodeEnvironment(Environment);

    [Fact]
    public async Task RunnerUnixSocketBindsMethodBodyAndReplayAndChecksGatewayBudget()
    {
        var directory = Directory.CreateTempSubdirectory("wd-run-rpc-");
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var key = RandomNumberGenerator.GetBytes(32);
            var keyFile = Path.Combine(directory.FullName, "key");
            var socket = Path.Combine(directory.FullName, "agent.sock");
            await File.WriteAllBytesAsync(keyFile, key, timeout.Token);
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
            builder.Logging.ClearProviders();
            builder.Configuration["Agent:CapabilityKeyFile"] = keyFile;
            builder.WebHost.ConfigureKestrel(options => options.ListenUnixSocket(socket, listen => listen.Protocols = HttpProtocols.Http2));
            builder.Services.AddGrpc(options => options.Interceptors.Add<CapabilityInterceptor>());
            builder.Services.AddSingleton<CapabilityValidator>();
            builder.Services.AddSingleton<RunnerCapabilities>();
            builder.Services.AddSingleton<Receiver>();
            await using var server = builder.Build();
            server.MapGrpcService<RunnerCapabilities>();
            server.MapGrpcService<Receiver>();
            await server.StartAsync(timeout.Token);
            using var gateway = new AgentGateway(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Agent:CapabilityKeyFile"] = keyFile, ["Agent:SocketPath"] = socket
            }).Build());
            var workspace = new WorkspaceDefinition(Guid.NewGuid(), "example", Actor.Subject, "nvme", WorkspaceStorageAllocation.Allocated,
                3, new(400, 512, 4096), Environment, DevelopmentRunnerBinding.Digest(EnvironmentJson), DateTimeOffset.UtcNow);
            var command = new WorkspaceRunCommand(Guid.NewGuid(), "node", ["/usr/local/bin/node", "--version"], 200, 256, 10);
            var started = await gateway.StartAsync(Actor, workspace, command, timeout.Token);
            var receiver = server.Services.GetRequiredService<Receiver>();
            var request = Assert.IsType<WorkspaceRunRequest>(receiver.LastRequest);
            var firstToken = receiver.LastToken;
            Assert.Equal(command.RunId, started.RunId);
            Assert.Equal(Actor.Subject, request.Storage.ActorSubject);
            Assert.Equal(command.Arguments, request.Argv.ToArray());
            Assert.Equal(started, await gateway.ObserveAsync(Actor, workspace, command, timeout.Token));
            await Assert.ThrowsAsync<ArgumentException>(() => gateway.StartAsync(Actor, workspace, command with { CpuMillis = 401 }, timeout.Token));
            await Assert.ThrowsAsync<ArgumentException>(() => gateway.ObserveAsync(Actor with { Subject = "other" }, workspace, command, timeout.Token));
            Assert.Equal(2, receiver.Calls);

            using var channel = GrpcChannel.ForAddress("http://localhost", new GrpcChannelOptions
            {
                HttpHandler = new SocketsHttpHandler
                {
                    UseProxy = false,
                    ConnectCallback = async (_, token) =>
                    {
                        var connection = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                        await connection.ConnectAsync(new UnixDomainSocketEndPoint(socket), token);
                        return new NetworkStream(connection, ownsSocket: true);
                    }
                }
            });
            var client = new DevelopmentRunnerService.DevelopmentRunnerServiceClient(channel);
            var expiry = DateTimeOffset.UtcNow.AddSeconds(30).ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
            Metadata Sign(string method, bool legacy = false)
            {
                var nonce = Guid.NewGuid().ToString("N");
                var payload = legacy ? $"{expiry}.{nonce}.{method}" :
                    DevelopmentRunnerBinding.Payload(expiry, nonce, method, DevelopmentRunnerBinding.Hash(request));
                return Headers($"{expiry}.{nonce}.{Convert.ToHexString(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(payload)))}");
            }
            var changed = request.Clone();
            changed.Argv[1] = "--help";
            foreach (var (body, metadata) in new[]
            {
                (request, Headers(firstToken)), (request, Sign(DevelopmentRunnerBinding.Start, legacy: true)),
                (request, Sign(DevelopmentRunnerBinding.Observe)), (changed, Sign(DevelopmentRunnerBinding.Start)),
                (request, Sign(DevelopmentRunnerBinding.Cancel)), (request, Sign(DevelopmentRunnerBinding.Reclaim)),
                (request, new Metadata())
            })
            {
                var denied = await Assert.ThrowsAsync<RpcException>(async () =>
                    await client.StartAsync(body, metadata, cancellationToken: timeout.Token));
                Assert.Equal(StatusCode.PermissionDenied, denied.StatusCode);
            }
            Assert.Equal(2, receiver.Calls);
            var forbidden = await Assert.ThrowsAsync<RpcException>(async () =>
                await client.CancelAsync(request, Sign(DevelopmentRunnerBinding.Reclaim), cancellationToken: timeout.Token));
            Assert.Equal(StatusCode.PermissionDenied, forbidden.StatusCode);
            Assert.Equal(started, await gateway.CancelAsync(Actor, workspace, command, timeout.Token));
            Assert.Equal(started, await gateway.ReclaimAsync(Actor, workspace, command, timeout.Token));
            Assert.Equal(4, receiver.Calls);
            receiver.ChangeInputHash = true;
            var invalid = await Assert.ThrowsAsync<RpcException>(() => gateway.ObserveAsync(Actor, workspace, command, timeout.Token));
            Assert.Equal(StatusCode.DataLoss, invalid.StatusCode);

            var artifactCommand = command with { Arguments = ["/usr/local/bin/node", "--test", "--test-reporter=junit",
                "--test-reporter-destination=/tmp/whaledeck-results/tests.xml"] };
            var artifactRun = request.Clone();
            artifactRun.Argv.Clear();
            artifactRun.Argv.Add(artifactCommand.Arguments);
            var report = new WorkspaceRunnerArtifact(WorkspaceTestFormat.JUnit, "Present", Receiver.Artifact.Length,
                Convert.ToHexStringLower(SHA256.HashData(Receiver.Artifact)));
            var binding = new WorkspaceRunnerReceipt(command.RunId, new string('a', 64), "Succeeded", 0, report);
            var artifact = new WorkspaceTestArtifactRequest
            {
                Run = artifactRun, RequestSha256 = binding.RequestSha256, ArtifactSha256 = report.Sha256, Size = (uint)report.Size
            };
            var artifactNonce = Guid.NewGuid().ToString("N");
            var artifactPayload = DevelopmentRunnerBinding.Payload(expiry, artifactNonce, DevelopmentRunnerBinding.ReadTestArtifact,
                DevelopmentRunnerBinding.Hash(artifact));
            var artifactHeaders = Headers($"{expiry}.{artifactNonce}.{Convert.ToHexString(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(artifactPayload)))}");
            var swapped = await Assert.ThrowsAsync<RpcException>(async () =>
                await client.RetireTestArtifactAsync(artifact, artifactHeaders, cancellationToken: timeout.Token));
            Assert.Equal(StatusCode.PermissionDenied, swapped.StatusCode);
            var modified = artifact.Clone();
            modified.Size++;
            foreach (var (body, headers) in new[] { (modified, artifactHeaders), (artifact, new Metadata()) })
            {
                using var deniedStream = client.ReadTestArtifact(body, headers, cancellationToken: timeout.Token);
                Assert.Equal(StatusCode.PermissionDenied,
                    (await Assert.ThrowsAsync<RpcException>(() => deniedStream.ResponseStream.MoveNext(timeout.Token))).StatusCode);
            }
            using (var allowed = client.ReadTestArtifact(artifact, artifactHeaders, cancellationToken: timeout.Token))
                Assert.True(await allowed.ResponseStream.MoveNext(timeout.Token));
            using (var replayed = client.ReadTestArtifact(artifact, artifactHeaders, cancellationToken: timeout.Token))
                Assert.Equal(StatusCode.PermissionDenied,
                    (await Assert.ThrowsAsync<RpcException>(() => replayed.ResponseStream.MoveNext(timeout.Token))).StatusCode);
            Assert.Equal(Receiver.Artifact, await gateway.ReadTestArtifactAsync(Actor, workspace, artifactCommand, binding, timeout.Token));
            await gateway.RetireTestArtifactAsync(Actor, workspace, artifactCommand, binding, timeout.Token);
            receiver.ChangeArtifact = true;
            var corrupted = await Assert.ThrowsAsync<WorkspaceRunnerException>(() =>
                gateway.ReadTestArtifactAsync(Actor, workspace, artifactCommand, binding, timeout.Token));
            Assert.Equal(WorkspaceRunnerFailure.Integrity, corrupted.Failure);

            receiver.ChangeInputHash = false;
            var reporting = artifactCommand with { RequireControl = true, ReportRetentionDays = 14 };
            server.Services.GetRequiredService<RunnerCapabilities>().TransferEnabled = false;
            var unsupported = await Assert.ThrowsAsync<WorkspaceRunnerException>(() =>
                gateway.StartAsync(Actor, workspace, reporting, timeout.Token));
            Assert.Equal(WorkspaceRunnerFailure.Unsupported, unsupported.Failure);
            Assert.Equal(report, (await gateway.ObserveAsync(Actor, workspace, reporting, timeout.Token)).TestReport);
            Assert.Equal(report, (await gateway.CancelAsync(Actor, workspace, reporting, timeout.Token)).TestReport);
            var capabilities = server.Services.GetRequiredService<RunnerCapabilities>();
            capabilities.TransferEnabled = true;
            var dotnetEnvironment = new WorkspaceEnvironment(1,
                [new("dotnet", "10.0.402", "registry.example/sdk@sha256:" + new string('c', 64))]);
            var dotnetWorkspace = workspace with { Environment = dotnetEnvironment,
                EnvironmentSha256 = DevelopmentRunnerBinding.Digest(DevelopmentWorkspaces.EncodeEnvironment(dotnetEnvironment)) };
            var dotnetBuild = command with { Runtime = "dotnet", Arguments = ["/usr/share/dotnet/dotnet", "build"] };
            var beforeRestore = receiver.Calls;
            foreach (var (minor, enabled) in new[] { (74u, true), (75u, false) })
            {
                capabilities.Minor = minor;
                capabilities.RestoreEnabled = enabled;
                foreach (var call in new Func<Task<WorkspaceRunnerReceipt>>[] {
                    () => gateway.StartAsync(Actor, dotnetWorkspace, dotnetBuild, timeout.Token),
                    () => gateway.ObserveAsync(Actor, dotnetWorkspace, dotnetBuild, timeout.Token),
                    () => gateway.CancelAsync(Actor, dotnetWorkspace, dotnetBuild, timeout.Token),
                    () => gateway.ReclaimAsync(Actor, dotnetWorkspace, dotnetBuild, timeout.Token) })
                {
                    var deniedRestore = await Assert.ThrowsAsync<WorkspaceRunnerException>(call);
                    Assert.Equal(WorkspaceRunnerFailure.RestoreRequired, deniedRestore.Failure);
                    Assert.Equal(beforeRestore, receiver.Calls);
                }
            }
            capabilities.RestoreEnabled = true;
            Assert.Equal("Succeeded", (await gateway.StartAsync(Actor, dotnetWorkspace, dotnetBuild, timeout.Token)).Status);
            Assert.Equal(beforeRestore + 1, receiver.Calls);

            var shared = command with { RequireControl = true, UseSharedBudget = true };
            capabilities.IdeEnabled = true;
            var beforeShared = receiver.Calls;
            foreach (var (minor, enabled) in new[] { (82u, true), (83u, false) })
            {
                capabilities.Minor = minor;
                capabilities.SharedBudgetEnabled = enabled;
                Assert.False(await gateway.SupportsSharedBudgetAsync(timeout.Token));
                var unavailable = await Assert.ThrowsAsync<WorkspaceRunnerException>(() =>
                    gateway.StartAsync(Actor, workspace, shared, timeout.Token));
                Assert.Equal(WorkspaceRunnerFailure.SharedBudgetRequired, unavailable.Failure);
                Assert.Equal(beforeShared, receiver.Calls);
            }
            Assert.Equal(started, await gateway.ObserveAsync(Actor, workspace, shared, timeout.Token));
            Assert.Equal(started, await gateway.CancelAsync(Actor, workspace, shared, timeout.Token));
            capabilities.SharedBudgetEnabled = true;
            Assert.True(await gateway.SupportsSharedBudgetAsync(timeout.Token));
            Assert.Equal(started, await gateway.StartAsync(Actor, workspace, shared, timeout.Token));
            Assert.Equal(beforeShared + 3, receiver.Calls);

            var bundle = WorkspaceRuns.BindCommand(Guid.NewGuid(), dotnetWorkspace, new("dotnet", "test"), 14,
                useSharedBudget: true, useTrxBundle: true);
            var beforeBundle = receiver.Calls;
            foreach (var (minor, enabled) in new[] { (83u, true), (84u, false) })
            {
                capabilities.Minor = minor;
                capabilities.TrxBundleEnabled = enabled;
                Assert.False(await gateway.SupportsTrxBundleAsync(timeout.Token));
                var bundleUnavailable = await Assert.ThrowsAsync<WorkspaceRunnerException>(() =>
                    gateway.StartAsync(Actor, dotnetWorkspace, bundle, timeout.Token));
                Assert.Equal(WorkspaceRunnerFailure.Unsupported, bundleUnavailable.Failure);
                Assert.Equal(beforeBundle, receiver.Calls);
            }
            capabilities.TrxBundleEnabled = true;
            Assert.True(await gateway.SupportsTrxBundleAsync(timeout.Token));
            var bundled = await gateway.StartAsync(Actor, dotnetWorkspace, bundle, timeout.Token);
            Assert.Equal(WorkspaceTestFormat.Trx, bundled.TestReport!.Format);
            Assert.True(DevelopmentRunnerBinding.IsTrxBundle(receiver.LastRequest!));
            Assert.Equal(beforeBundle + 1, receiver.Calls);

            var coverage = WorkspaceRuns.BindCommand(Guid.NewGuid(), dotnetWorkspace, new("dotnet", "test"), 14,
                useSharedBudget: true, useCoverage: true);
            var beforeCoverage = receiver.Calls;
            foreach (var (minor, enabled) in new[] { (84u, true), (85u, false) })
            {
                capabilities.Minor = minor;
                capabilities.CoverageEnabled = enabled;
                Assert.False(await gateway.SupportsCoverageAsync(timeout.Token));
                var coverageUnavailable = await Assert.ThrowsAsync<WorkspaceRunnerException>(() =>
                    gateway.StartAsync(Actor, dotnetWorkspace, coverage, timeout.Token));
                Assert.Equal(WorkspaceRunnerFailure.Unsupported, coverageUnavailable.Failure);
                Assert.Equal(beforeCoverage, receiver.Calls);
            }
            capabilities.CoverageEnabled = true;
            Assert.True(await gateway.SupportsCoverageAsync(timeout.Token));
            var covered = await gateway.StartAsync(Actor, dotnetWorkspace, coverage, timeout.Token);
            Assert.Equal(WorkspaceTestFormat.Trx, covered.TestReport!.Format);
            Assert.True(DevelopmentRunnerBinding.IsCoverage(receiver.LastRequest!));
            Assert.Equal(beforeCoverage + 1, receiver.Calls);

            capabilities.Minor = 87;
            capabilities.SourceEnabled = true;
            capabilities.DiagnosticsEnabled = true;
            var beforeFeatures = capabilities.Calls;
            var features = await gateway.GetFeaturesAsync(new("dotnet", "test"), timeout.Token);
            Assert.True(features.Coverage && features.Source && features.Diagnostics && features.SharedBudget);
            Assert.Equal(beforeFeatures + 1, capabilities.Calls);
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public void HostReceiptRequiresMatchingWireDigestAndTerminalExitSemantics()
    {
        var request = new WorkspaceRunRequest { RunId = Guid.NewGuid().ToString("N"), Storage = new() };
        string Reply(string status, int? code, string input) => JsonSerializer.Serialize(new
        {
            runId = request.RunId, requestSha256 = new string('a', 64), inputSha256 = input, status, runtimeExitCode = code
        });
        var digest = DevelopmentRunnerBinding.Digest(DevelopmentRunnerBinding.HostInput(request));
        foreach (var status in new[] { "TimedOut", "Cancelled", "Interrupted" })
            Assert.False(DevelopmentRunnerGrpcService.ParseReceipt(request, Reply(status, null, digest)).HasRuntimeExitCode);
        Assert.Equal(9, DevelopmentRunnerGrpcService.ParseReceipt(request, Reply("Failed", 9, digest)).RuntimeExitCode);
        foreach (var invalid in new[] { Reply("Succeeded", 9, digest), Reply("TimedOut", 0, digest), Reply("Succeeded", 0, new string('0', 64)) })
            Assert.Equal(StatusCode.DataLoss, Assert.Throws<RpcException>(() => DevelopmentRunnerGrpcService.ParseReceipt(request, invalid)).StatusCode);
    }

    [Fact]
    public void TestArtifactManifestMustMatchExactCommandFormatAndTerminalStatus()
    {
        var request = new WorkspaceRunRequest { RunId = Guid.NewGuid().ToString("N"), Storage = new(), Runtime = "node" };
        request.Argv.Add(["/usr/local/bin/node", "--test", "--test-reporter=junit",
            "--test-reporter-destination=/tmp/whaledeck-results/tests.xml"]);
        var digest = new string('a', 64);
        string Reply(object report, string status = "Succeeded", int? exitCode = 0) => JsonSerializer.Serialize(new
        {
            runId = request.RunId, requestSha256 = digest, inputSha256 = DevelopmentRunnerBinding.Digest(DevelopmentRunnerBinding.HostInput(request)),
            status, runtimeExitCode = exitCode, testReport = report
        });
        var present = new { format = "JUnit", state = "Present", size = 27, sha256 = digest };
        Assert.Equal((uint)27, DevelopmentRunnerGrpcService.ParseReceipt(request, Reply(present)).TestReport.Size);
        Assert.Equal("Unavailable", DevelopmentRunnerGrpcService.ParseReceipt(request,
            Reply(new { format = "JUnit", state = "Unavailable" }, "Interrupted", null)).TestReport.State);
        foreach (var invalid in new[] { Reply(present with { format = "Trx" }),
            Reply(present with { size = DevelopmentRunnerBinding.MaximumArtifactBytes + 1 }), Reply(present, "Cancelled", null),
            Reply(new { format = "JUnit", state = "Missing", size = 0 }) })
            Assert.Equal(StatusCode.DataLoss, Assert.Throws<RpcException>(() => DevelopmentRunnerGrpcService.ParseReceipt(request, invalid)).StatusCode);
        request.Argv[3] += ".custom";
        Assert.Equal(StatusCode.DataLoss,
            Assert.Throws<RpcException>(() => DevelopmentRunnerGrpcService.ParseReceipt(request, Reply(present))).StatusCode);
    }

    [Fact]
    public void SourceReceiptRequiresARequestedFingerprintAndOnlyKnownComparisons()
    {
        var request = new WorkspaceRunRequest { RunId = Guid.NewGuid().ToString("N"), Storage = new(), CaptureSource = true };
        var expected = new string('c', 64);
        string Reply(string fingerprint, bool? changed, string status = "Succeeded")
        {
            using var document = JsonDocument.Parse(JsonSerializer.Serialize(new
            {
                runId = request.RunId, requestSha256 = new string('a', 64),
                inputSha256 = DevelopmentRunnerBinding.Digest(DevelopmentRunnerBinding.HostInput(request)),
                status, runtimeExitCode = status == "Succeeded" ? 0 : (int?)null
            }));
            var values = document.RootElement.EnumerateObject().ToDictionary(field => field.Name, field => (object)field.Value);
            values.Add("source", changed is { } result ? new { fingerprint, changedDuringRun = result } : new { fingerprint });
            return JsonSerializer.Serialize(values);
        }
        Assert.True(DevelopmentRunnerGrpcService.ParseReceipt(request, Reply(expected, true)).Source.ChangedDuringRun);
        var recovered = DevelopmentRunnerGrpcService.ParseReceipt(request, Reply(expected, null, "Interrupted"));
        Assert.Equal(expected, recovered.Source.Fingerprint);
        Assert.False(recovered.Source.HasChangedDuringRun);
        Assert.Throws<RpcException>(() => DevelopmentRunnerGrpcService.ParseReceipt(request, Reply(expected, false, "Cancelled")));
        Assert.Throws<RpcException>(() => DevelopmentRunnerGrpcService.ParseReceipt(request, Reply("untrusted", false)));
        request.CaptureSource = false;
        Assert.DoesNotContain("captureSource", DevelopmentRunnerBinding.HostInput(request));
        Assert.Throws<RpcException>(() => DevelopmentRunnerGrpcService.ParseReceipt(request, Reply(expected, null)));
    }

    [Fact]
    public void DiagnosticsRequireNegotiatedScopeAndBoundedStructuredEvidence()
    {
        var request = new WorkspaceRunRequest { RunId = Guid.NewGuid().ToString("N"), Storage = new(), CaptureDiagnostics = true };
        string[] categories = ["PermissionDenied"];
        string Reply(string code = "CS0103", string resource = "memory.peak:bytes", ulong amount = 123456,
            string status = "Failed", bool limited = true, int samples = 1) => JsonSerializer.Serialize(new
        {
            runId = request.RunId, requestSha256 = new string('a', 64),
            inputSha256 = DevelopmentRunnerBinding.Digest(DevelopmentRunnerBinding.HostInput(request)),
            status, runtimeExitCode = status == "Failed" ? 1 : (int?)null,
            diagnostics = new
            {
                outputBytes = 2_000_000, scannedBytes = 1_048_576, scanLimitBytes = 1_048_576, scanLimited = limited,
                untrustedErrorCodes = new[] { code }, errorCodesLimited = false,
                untrustedCategories = categories, resourceSamples = samples,
                resourceMaxima = new Dictionary<string, ulong> { [resource] = amount }
            }
        });
        var diagnostics = DevelopmentRunnerGrpcService.ParseReceipt(request, Reply()).Diagnostics;
        Assert.Equal("CS0103", Assert.Single(diagnostics.UntrustedErrorCodes));
        Assert.Equal(123456ul, diagnostics.ResourceMaxima["memory.peak:bytes"]);
        Assert.True(diagnostics.ScanLimited);
        foreach (var invalid in new[]
        {
            Reply(code: "private-token"), Reply(resource: "internal-path"), Reply(amount: 9_007_199_254_740_992),
            Reply(status: "Cancelled"), Reply(limited: false), Reply(samples: 0)
        })
            Assert.Throws<RpcException>(() => DevelopmentRunnerGrpcService.ParseReceipt(request, invalid));
        request.CaptureDiagnostics = false;
        Assert.DoesNotContain("captureDiagnostics", DevelopmentRunnerBinding.HostInput(request));
        Assert.Throws<RpcException>(() => DevelopmentRunnerGrpcService.ParseReceipt(request, Reply()));
    }

    [Fact]
    public void ResourceTimelineIsBoundToTheRunAndRejectsInvalidCounters()
    {
        var request = new WorkspaceRunRequest
        {
            RunId = Guid.NewGuid().ToString("N"), Storage = new(), CaptureDiagnostics = true, CaptureResourceTimeline = true
        };
        string Reply(uint endMs = 450, ulong endCpu = 65000, int length = 2)
        {
            var points = Enumerable.Range(0, length).Select(index => new
            {
                elapsedMs = index == 0 ? 0u : endMs + (uint)index - 1,
                cpuUsageUsec = index == 0 ? 12000ul : endCpu,
                memoryCurrentBytes = 89000ul
            }).ToArray();
            return JsonSerializer.Serialize(new
            {
                runId = request.RunId, requestSha256 = new string('a', 64),
                inputSha256 = DevelopmentRunnerBinding.Digest(DevelopmentRunnerBinding.HostInput(request)),
                status = "TimedOut", runtimeExitCode = (int?)null,
                diagnostics = new
                {
                    outputBytes = 0, scannedBytes = 0, scanLimitBytes = 1_048_576, scanLimited = false,
                    untrustedErrorCodes = Array.Empty<string>(), errorCodesLimited = false,
                    untrustedCategories = Array.Empty<string>(), resourceSamples = 80,
                    resourceMaxima = new Dictionary<string, ulong> { ["cpu.stat:usage_usec"] = 65000 },
                    resourceTimeline = new { points, limited = false }
                }
            });
        }

        Assert.Contains("captureResourceTimeline", DevelopmentRunnerBinding.HostInput(request));
        var received = DevelopmentRunnerGrpcService.ParseReceipt(request, Reply()).Diagnostics.ResourceTimeline;
        Assert.Equal(450u, received.Points[1].ElapsedMs);
        Assert.Equal(65000ul, received.Points[1].CpuUsageUsec);
        Assert.Equal(89000ul, received.Points[1].MemoryCurrentBytes);
        foreach (var invalid in new[] { Reply(endMs: 0), Reply(endCpu: 1), Reply(endCpu: 65001), Reply(length: 65) })
            Assert.Equal(StatusCode.DataLoss,
                Assert.Throws<RpcException>(() => DevelopmentRunnerGrpcService.ParseReceipt(request, invalid)).StatusCode);
        request.CaptureResourceTimeline = false;
        Assert.DoesNotContain("captureResourceTimeline", DevelopmentRunnerBinding.HostInput(request));
        Assert.Throws<RpcException>(() => DevelopmentRunnerGrpcService.ParseReceipt(request, Reply()));
    }

    [Fact]
    public void LiveResourcesRequireOptInAndMatchTheExactRunInput()
    {
        var request = new WorkspaceRunRequest
        {
            RunId = Guid.NewGuid().ToString("N"), Storage = new(), CaptureDiagnostics = true,
            CaptureResourceTimeline = true
        };
        var inputSha256 = DevelopmentRunnerBinding.Digest(DevelopmentRunnerBinding.HostInput(request));
        var points = new[] { new { elapsedMs = 0, cpuUsageUsec = 42, memoryCurrentBytes = 123456 } };
        string Reply(object? timeline, string? runId = null, string? input = null) => JsonSerializer.Serialize(new
        {
            runId = runId ?? request.RunId, requestSha256 = new string('a', 64), inputSha256 = input ?? inputSha256,
            resourceTimeline = timeline
        });

        var live = new { points, limited = false };
        var received = DevelopmentRunnerGrpcService.ParseLiveResources(request, Reply(live));
        Assert.Equal(123456ul, Assert.Single(received.ResourceTimeline.Points).MemoryCurrentBytes);
        Assert.Null(DevelopmentRunnerGrpcService.ParseLiveResources(request, Reply(null)).ResourceTimeline);
        foreach (var invalid in new[]
        {
            Reply(live, runId: Guid.NewGuid().ToString("N")), Reply(live, input: new string('b', 64)),
            Reply(new { points = Array.Empty<object>(), limited = false }),
            Reply(new { points = Enumerable.Repeat(points[0], 65), limited = false })
        })
            Assert.Equal(StatusCode.DataLoss,
                Assert.Throws<RpcException>(() => DevelopmentRunnerGrpcService.ParseLiveResources(request, invalid)).StatusCode);

        request.CaptureResourceTimeline = false;
        Assert.Throws<RpcException>(() => DevelopmentRunnerGrpcService.ParseLiveResources(request, Reply(live)));
    }

    [Fact]
    public void LiveOutputAllowsOnlyBoundStructuredEntries()
    {
        var request = new WorkspaceRunRequest
        {
            RunId = Guid.NewGuid().ToString("N"), Storage = new(), CaptureDiagnostics = true,
            CaptureResourceTimeline = true, CaptureOutput = true
        };
        string Reply(object[] items, bool limited = false) => JsonSerializer.Serialize(new
        {
            runId = request.RunId, requestSha256 = new string('a', 64),
            inputSha256 = DevelopmentRunnerBinding.Digest(DevelopmentRunnerBinding.HostInput(request)),
            resourceTimeline = (object?)null,
            outputLog = new { items, limited }
        });

        var error = new { sequence = 1, elapsedMs = 200, stream = "stderr", kind = "CompilerError", code = "CS0103" };
        var parsed = DevelopmentRunnerGrpcService.ParseLiveResources(request, Reply([error]));
        Assert.Equal("CS0103", Assert.Single(parsed.OutputLog.Items).Code);

        foreach (var invalid in new[]
        {
            Reply([error with { code = "private-data" }]), Reply([error with { sequence = 2 }]),
            Reply([error, error with { sequence = 2, elapsedMs = 199 }]), Reply([error with { stream = "input" }]),
            Reply([new { sequence = 1, elapsedMs = 20, stream = "stdout", kind = "Other", message = "private-data" }]),
            Reply(Enumerable.Range(1, 49).Select(sequence => (object)(error with { sequence = sequence })).ToArray())
        })
            Assert.Equal(StatusCode.DataLoss,
                Assert.Throws<RpcException>(() => DevelopmentRunnerGrpcService.ParseLiveResources(request, invalid)).StatusCode);

        var original = Reply([error]);
        request.CaptureOutput = false;
        Assert.DoesNotContain("captureOutput", DevelopmentRunnerBinding.HostInput(request));
        Assert.Throws<RpcException>(() => DevelopmentRunnerGrpcService.ParseLiveResources(request, original));
    }

    [Fact]
    public void PostgresDependencyFailureRequiresServiceOptInAndNoWorkloadExit()
    {
        var request = new WorkspaceRunRequest
        {
            RunId = Guid.NewGuid().ToString("N"), Storage = new(), Runtime = "dotnet", WorkspaceServices = true
        };
        request.Argv.AddRange(["/usr/share/dotnet/dotnet", "build"]);
        string Reply(int? exitCode) => JsonSerializer.Serialize(new
        {
            runId = request.RunId, requestSha256 = new string('a', 64),
            inputSha256 = DevelopmentRunnerBinding.Digest(DevelopmentRunnerBinding.HostInput(request)),
            status = "DependencyFailed", runtimeExitCode = exitCode
        });

        Assert.Equal("DependencyFailed", DevelopmentRunnerGrpcService.ParseReceipt(request, Reply(null)).Status);
        Assert.Throws<RpcException>(() => DevelopmentRunnerGrpcService.ParseReceipt(request, Reply(1)));
        request.WorkspaceServices = false;
        Assert.Throws<RpcException>(() => DevelopmentRunnerGrpcService.ParseReceipt(request, Reply(null)));
    }

    [Fact]
    public void DiagnosticLocationsAreBoundToTheRequestAndValidated()
    {
        var request = new WorkspaceRunRequest { RunId = Guid.NewGuid().ToString("N"), Storage = new(), Runtime = "dotnet",
            CaptureDiagnostics = true, CaptureDiagnosticLocations = true };
        string Reply(string file = "源码/Program.cs", int line = 8, int column = 12) => JsonSerializer.Serialize(new
        {
            runId = request.RunId, requestSha256 = new string('a', 64),
            inputSha256 = DevelopmentRunnerBinding.Digest(DevelopmentRunnerBinding.HostInput(request)),
            status = "Failed", runtimeExitCode = 1,
            diagnostics = new
            {
                outputBytes = 289, scannedBytes = 289, scanLimitBytes = 1048576, scanLimited = false,
                untrustedErrorCodes = Array.Empty<string>(), errorCodesLimited = false,
                untrustedCategories = Array.Empty<string>(), resourceSamples = 0,
                resourceMaxima = new Dictionary<string, ulong>(),
                locations = new { items = new[] { new { file, line, column, code = "CS0103" } }, limited = false }
            }
        });
        var position = Assert.Single(DevelopmentRunnerGrpcService.ParseReceipt(request, Reply()).Diagnostics.Locations.Items);
        Assert.Equal("源码/Program.cs", position.File);
        Assert.Equal(8u, position.Line);
        Assert.Equal(12u, position.Column);
        foreach (var invalid in new[] { Reply("../../Program.cs"), Reply("/etc/Program.cs"), Reply("fake.txt"), Reply(line: 0),
                                       Reply(column: 1000001), Reply("bad\nProgram.cs") })
            Assert.Throws<RpcException>(() => DevelopmentRunnerGrpcService.ParseReceipt(request, invalid));
        request.CaptureDiagnosticLocations = false;
        Assert.DoesNotContain("captureDiagnosticLocations", DevelopmentRunnerBinding.HostInput(request));
        Assert.Throws<RpcException>(() => DevelopmentRunnerGrpcService.ParseReceipt(request, Reply()));
    }

    [Fact]
    public void DependencyLocksAreBoundToTheSignedSourceRequest()
    {
        var request = new WorkspaceRunRequest { RunId = Guid.NewGuid().ToString("N"), Storage = new(),
            CaptureSource = true, CaptureDependencyLocks = true };
        var digest = new string('d', 64);
        string Reply(object source) => JsonSerializer.Serialize(new
        {
            runId = request.RunId, requestSha256 = new string('a', 64),
            inputSha256 = DevelopmentRunnerBinding.Digest(DevelopmentRunnerBinding.HostInput(request)),
            status = "Interrupted", runtimeExitCode = (int?)null, source
        });
        string WithLock(string file, string sha256) => Reply(new
        {
            fingerprint = digest,
            dependencyLocks = new { files = new[] { new { file, sha256 } }, limited = false }
        });
        var result = DevelopmentRunnerGrpcService.ParseReceipt(request, WithLock("前端/pnpm-lock.yaml", digest));
        Assert.Equal("前端/pnpm-lock.yaml", Assert.Single(result.Source.DependencyLocks.Files).File);
        Assert.Throws<RpcException>(() => DevelopmentRunnerGrpcService.ParseReceipt(request, WithLock("../yarn.lock", digest)));
        Assert.Throws<RpcException>(() => DevelopmentRunnerGrpcService.ParseReceipt(request, WithLock("private.txt", digest)));
        Assert.Throws<RpcException>(() => DevelopmentRunnerGrpcService.ParseReceipt(request, WithLock("yarn.lock", "unknown")));
        Assert.Throws<RpcException>(() => DevelopmentRunnerGrpcService.ParseReceipt(request, Reply(new { fingerprint = digest })));
        request.CaptureDependencyLocks = false;
        Assert.Throws<RpcException>(() => DevelopmentRunnerGrpcService.ParseReceipt(request, WithLock("yarn.lock", digest)));
        Assert.Null(DevelopmentRunnerGrpcService.ParseReceipt(request, Reply(new { fingerprint = digest })).Source.DependencyLocks);
    }

    [Fact]
    public void StackFramesAreBoundToOptInAndKeepReportedOrder()
    {
        var request = new WorkspaceRunRequest { RunId = Guid.NewGuid().ToString("N"), Storage = new(), Runtime = "dotnet",
            CaptureDiagnostics = true, CaptureDiagnosticLocations = true, CaptureStackFrames = true };
        string Reply(string firstFile = "tests/Case.cs", uint firstLine = 10, bool includeFrames = true, int scanned = 289)
        {
            var body = JsonSerializer.SerializeToNode(new
            {
                runId = request.RunId, requestSha256 = new string('a', 64),
                inputSha256 = DevelopmentRunnerBinding.Digest(DevelopmentRunnerBinding.HostInput(request)),
                status = "Failed", runtimeExitCode = 1,
                diagnostics = new
                {
                    outputBytes = scanned, scannedBytes = scanned, scanLimitBytes = 1048576, scanLimited = false,
                    untrustedErrorCodes = Array.Empty<string>(), errorCodesLimited = false,
                    untrustedCategories = Array.Empty<string>(), resourceSamples = 0,
                    resourceMaxima = new Dictionary<string, ulong>(),
                    locations = new { items = Array.Empty<object>(), limited = false },
                    stackFrames = new { items = new[] { new { file = firstFile, line = firstLine },
                        new { file = "tests/Caller.cs", line = 2u } }, limited = false }
                }
            })!.AsObject();
            if (!includeFrames) body["diagnostics"]!.AsObject().Remove("stackFrames");
            return body.ToJsonString();
        }
        Assert.Contains("captureStackFrames", DevelopmentRunnerBinding.HostInput(request));
        var frames = DevelopmentRunnerGrpcService.ParseReceipt(request, Reply()).Diagnostics.StackFrames.Items;
        Assert.Equal(new[] { ("tests/Case.cs", 10u), ("tests/Caller.cs", 2u) }, frames.Select(frame => (frame.File, frame.Line)));
        foreach (var invalid in new[] { Reply("/etc/Case.cs"), Reply(firstLine: 0), Reply("tests/Caller.cs", 2),
                                       Reply(includeFrames: false), Reply(scanned: 0) })
            Assert.Throws<RpcException>(() => DevelopmentRunnerGrpcService.ParseReceipt(request, invalid));
        request.CaptureStackFrames = false;
        Assert.DoesNotContain("captureStackFrames", DevelopmentRunnerBinding.HostInput(request));
        Assert.Null(DevelopmentRunnerGrpcService.ParseReceipt(request, Reply(includeFrames: false)).Diagnostics.StackFrames);
        Assert.Throws<RpcException>(() => DevelopmentRunnerGrpcService.ParseReceipt(request, Reply()));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NodeStackFramesRequireTheBoundReporterCommandAndColumn(bool coverage)
    {
        var workspace = new WorkspaceDefinition(Guid.NewGuid(), "workspace", Actor.Subject, "nvme-main", WorkspaceStorageAllocation.Allocated,
            2, new(1000, 1024, 1024), Environment, DevelopmentRunnerBinding.Digest(EnvironmentJson), DateTimeOffset.UtcNow);
        var command = WorkspaceRuns.BindCommand(Guid.NewGuid(), workspace, new("node", "test"), 14,
            useCoverage: coverage, captureDiagnostics: true, captureStackFrames: true);
        var request = new WorkspaceRunRequest
        {
            RunId = command.RunId.ToString("N"), Runtime = command.Runtime, EnvironmentJson = EnvironmentJson,
            CpuMillis = 1000, MemoryMib = 1024, DeadlineSeconds = 300,
            CaptureDiagnostics = command.CaptureDiagnostics, CaptureStackFrames = command.CaptureStackFrames,
            Storage = new() { StorageRootId = workspace.StorageRootId, WorkspaceId = workspace.Id.ToString("D"),
                EnvironmentSha256 = workspace.EnvironmentSha256, DiskMib = 1024, ActorSubject = Actor.Subject, TraceId = Actor.TraceId }
        };
        request.Argv.AddRange(command.Arguments);
        Assert.True(DevelopmentRunnerBinding.IsValid(request));
        Assert.Equal(coverage, DevelopmentRunnerBinding.IsCoverage(request));
        Assert.Equal("JUnit", DevelopmentRunnerBinding.ReportFormat(request));
        var observed = new WorkspaceRunDiagnostics { OutputBytes = 300, ScannedBytes = 300, ScanLimitBytes = 1048576,
            StackFrames = new() };
        var frame = new WorkspaceRunStackFrame { File = "tests/示例 case.mjs", Line = 4, Column = 9 };
        observed.StackFrames.Items.Add(frame);
        Assert.True(DevelopmentRunDiagnosticsBinding.IsValid(observed, captureStackFrames: true, nodeStackFrames: true));
        frame.ClearColumn();
        Assert.False(DevelopmentRunDiagnosticsBinding.IsValid(observed, captureStackFrames: true, nodeStackFrames: true));
        frame.Column = 0;
        Assert.False(DevelopmentRunDiagnosticsBinding.IsValid(observed, captureStackFrames: true, nodeStackFrames: true));
        Assert.False(DevelopmentRunDiagnosticsBinding.IsValid(observed));
        request.Argv.RemoveAt(request.Argv.Count - 1);
        request.Argv.RemoveAt(request.Argv.Count - 1);
        Assert.False(DevelopmentRunnerBinding.IsValid(request));
        request.CaptureStackFrames = false;
        Assert.True(DevelopmentRunnerBinding.IsValid(request));
        Assert.Equal("JUnit", DevelopmentRunnerBinding.ReportFormat(request));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void PythonTestsUseTheBoundPytestReportCommand(bool coverage, bool stackFrames)
    {
        var environment = new WorkspaceEnvironment(1, [new("python", "3.13.18", "registry.example/python@sha256:" + new string('d', 64))]);
        var environmentJson = DevelopmentWorkspaces.EncodeEnvironment(environment);
        var workspace = new WorkspaceDefinition(Guid.NewGuid(), "workspace", Actor.Subject, "nvme-main", WorkspaceStorageAllocation.Allocated,
            2, new(1000, 1024, 1024), environment, DevelopmentRunnerBinding.Digest(environmentJson), DateTimeOffset.UtcNow);
        var command = WorkspaceRuns.BindCommand(Guid.NewGuid(), workspace, new("python", "test"), 14,
            useCoverage: coverage, captureSource: true, captureDiagnostics: true, captureStackFrames: stackFrames);
        var request = new WorkspaceRunRequest
        {
            RunId = command.RunId.ToString("N"), Runtime = command.Runtime, EnvironmentJson = environmentJson,
            CpuMillis = 1000, MemoryMib = 1024, DeadlineSeconds = 180, CaptureSource = true, CaptureDiagnostics = true,
            CaptureStackFrames = command.CaptureStackFrames,
            Storage = new() { StorageRootId = workspace.StorageRootId, WorkspaceId = workspace.Id.ToString("D"),
                EnvironmentSha256 = workspace.EnvironmentSha256, DiskMib = 1024, ActorSubject = Actor.Subject, TraceId = Actor.TraceId }
        };
        request.Argv.AddRange(command.Arguments);
        Assert.True(DevelopmentRunnerBinding.IsValid(request));
        Assert.Equal(coverage, DevelopmentRunnerBinding.IsCoverage(request));
        Assert.Equal("JUnit", DevelopmentRunnerBinding.ReportFormat(request));
        Assert.Equal(stackFrames, request.Argv.Contains("--tb=native"));
        request.Argv.Add("--collect-only");
        Assert.False(DevelopmentRunnerBinding.IsValid(request));
        Assert.Null(DevelopmentRunnerBinding.ReportFormat(request));
    }

    private static Metadata Headers(string value) => new() { { "x-whaledeck-capability", value } };

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DotnetTestFormatsKeepLegacyReceiptCompatibility(bool legacy)
    {
        var request = new WorkspaceRunRequest { Runtime = "dotnet" };
        request.Argv.Add(["/usr/share/dotnet/dotnet", "test"]);
        if (legacy) request.Argv.Add("--no-restore");
        request.Argv.Add(["--results-directory", "/tmp/whaledeck-results", "--logger", "trx;LogFileName=tests.trx"]);
        Assert.Equal("Trx", DevelopmentRunnerBinding.ReportFormat(request));
        Assert.Equal(!legacy, DevelopmentRunnerBinding.RequiresRestoreSupport(request));
        request.Argv.Add("--unknown");
        Assert.Null(DevelopmentRunnerBinding.ReportFormat(request));
    }

    public sealed class RunnerCapabilities : AgentService.AgentServiceBase
    {
        public bool TransferEnabled { get; set; } = true;
        public bool RestoreEnabled { get; set; }
        public bool IdeEnabled { get; set; }
        public bool SharedBudgetEnabled { get; set; }
        public bool TrxBundleEnabled { get; set; }
        public bool CoverageEnabled { get; set; }
        public bool SourceEnabled { get; set; }
        public bool DiagnosticsEnabled { get; set; }
        public int Calls { get; private set; }
        public uint? Minor { get; set; }

        public override Task<CapabilitiesResponse> GetCapabilities(Google.Protobuf.WellKnownTypes.Empty request, ServerCallContext context)
        {
            Calls++;
            var result = new CapabilitiesResponse
            {
                ProtocolMajor = 1, ProtocolMinor = Minor ?? (TransferEnabled ? DevelopmentRunnerBinding.ArtifactTransferProtocolMinor :
                    DevelopmentRunnerBinding.ReportProtocolMinor)
            };
            result.Capabilities.Add([DevelopmentRunnerBinding.Capability, DevelopmentRunnerBinding.ControlCapability,
                DevelopmentRunnerBinding.ReportCapability]);
            if (TransferEnabled) result.Capabilities.Add(DevelopmentRunnerBinding.ArtifactTransferCapability);
            if (RestoreEnabled) result.Capabilities.Add(DevelopmentRunnerBinding.RestoreCapability);
            if (IdeEnabled) result.Capabilities.Add(DevelopmentRunnerBinding.IdeCapability);
            if (SharedBudgetEnabled) result.Capabilities.Add(DevelopmentRunnerBinding.SharedBudgetCapability);
            if (TrxBundleEnabled) result.Capabilities.Add(DevelopmentRunnerBinding.TrxBundleCapability);
            if (CoverageEnabled) result.Capabilities.Add(DevelopmentRunnerBinding.CoverageCapability);
            if (SourceEnabled) result.Capabilities.Add(DevelopmentRunnerBinding.SourceCapability);
            if (DiagnosticsEnabled) result.Capabilities.Add(DevelopmentRunnerBinding.DiagnosticsCapability);
            return Task.FromResult(result);
        }
    }

    public sealed class Receiver : DevelopmentRunnerService.DevelopmentRunnerServiceBase
    {
        internal static byte[] Artifact { get; } = Enumerable.Repeat((byte)42, DevelopmentRunnerBinding.ArtifactChunkBytes + 1).ToArray();
        public WorkspaceRunRequest? LastRequest { get; private set; }
        public string LastToken { get; private set; } = "";
        public int Calls { get; private set; }
        public bool ChangeInputHash { get; set; }
        public bool ChangeArtifact { get; set; }

        public override Task<WorkspaceRunReceipt> Start(WorkspaceRunRequest request, ServerCallContext context) => Reply(request, context);
        public override Task<WorkspaceRunReceipt> Observe(WorkspaceRunRequest request, ServerCallContext context) => Reply(request, context);
        public override Task<WorkspaceRunReceipt> Cancel(WorkspaceRunRequest request, ServerCallContext context) => Reply(request, context);
        public override Task<WorkspaceRunReceipt> Reclaim(WorkspaceRunRequest request, ServerCallContext context) => Reply(request, context);

        public override async Task ReadTestArtifact(WorkspaceTestArtifactRequest request,
            IServerStreamWriter<WorkspaceTestArtifactChunk> responseStream, ServerCallContext context)
        {
            await responseStream.WriteAsync(new WorkspaceTestArtifactChunk
                { Content = ByteString.CopyFrom(Artifact, 0, DevelopmentRunnerBinding.ArtifactChunkBytes) });
            await responseStream.WriteAsync(new WorkspaceTestArtifactChunk { Content = ByteString.CopyFrom([ChangeArtifact ? (byte)0 : Artifact[^1]]) });
        }

        public override Task<WorkspaceTestArtifactRetirement> RetireTestArtifact(WorkspaceTestArtifactRequest request, ServerCallContext context) =>
            Task.FromResult(new WorkspaceTestArtifactRetirement { RunId = request.Run.RunId, RequestSha256 = request.RequestSha256,
                ArtifactSha256 = request.ArtifactSha256, Size = request.Size,
                InputSha256 = DevelopmentRunnerBinding.Digest(DevelopmentRunnerBinding.HostInput(request)) });

        private Task<WorkspaceRunReceipt> Reply(WorkspaceRunRequest request, ServerCallContext context)
        {
            LastRequest = request;
            LastToken = context.RequestHeaders.GetValue("x-whaledeck-capability")!;
            Calls++;
            return Task.FromResult(new WorkspaceRunReceipt
            {
                RunId = request.RunId, Status = "Succeeded", RuntimeExitCode = 0, RequestSha256 = new string('a', 64),
                InputSha256 = ChangeInputHash ? new string('0', 64) : DevelopmentRunnerBinding.Digest(DevelopmentRunnerBinding.HostInput(request)),
                TestReport = DevelopmentRunnerBinding.ReportFormat(request) is { } format ? new()
                {
                    Format = format, State = "Present", Size = (uint)Artifact.Length,
                    Sha256 = Convert.ToHexStringLower(SHA256.HashData(Artifact))
                } : null
            });
        }
    }
}
