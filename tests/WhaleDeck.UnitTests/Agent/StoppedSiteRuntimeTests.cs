using System.Runtime.Versioning;
using System.Runtime.CompilerServices;
using System.Text.Json;
using WhaleDeck.Agent.Sites;

namespace WhaleDeck.UnitTests.Agent;

[SupportedOSPlatform("linux")]
public sealed class StoppedSiteRuntimeTests
{
    [Fact]
    public void AnExitedZeroInstanceWithAnActualCompletedLifetimeCanBeInspectedForMaintenance()
    {
        using var state = JsonDocument.Parse(JsonSerializer.Serialize(State()));
        Assert.True(DockerStaticSiteRuntime.IsCleanlyStopped(state.RootElement));
    }

    [Theory]
    [InlineData("Status", "created")]
    [InlineData("Status", "running")]
    [InlineData("Running", true)]
    [InlineData("Running", "false")]
    [InlineData("Paused", true)]
    [InlineData("Restarting", true)]
    [InlineData("OOMKilled", true)]
    [InlineData("Dead", true)]
    [InlineData("Pid", 1)]
    [InlineData("Pid", "0")]
    [InlineData("ExitCode", 137)]
    [InlineData("ExitCode", "0")]
    [InlineData("Error", "failed")]
    [InlineData("StartedAt", "0001-01-01T00:00:00Z")]
    [InlineData("StartedAt", "not-a-time")]
    [InlineData("FinishedAt", "2025-01-01T00:00:00Z")]
    public void CrashesLiveInstancesAndMalformedStateCannotBecomeStoppedResumeCandidates(string field, object value)
    {
        var values = State(); values[field] = value;
        using var state = JsonDocument.Parse(JsonSerializer.Serialize(values));
        Assert.False(DockerStaticSiteRuntime.IsCleanlyStopped(state.RootElement));
    }

    [Theory]
    [InlineData("Running")]
    [InlineData("Pid")]
    [InlineData("ExitCode")]
    [InlineData("Error")]
    [InlineData("StartedAt")]
    [InlineData("FinishedAt")]
    public void MissingOrNullFieldsFailClosed(string field)
    {
        var values = State(); values.Remove(field);
        using var missing = JsonDocument.Parse(JsonSerializer.Serialize(values));
        Assert.False(DockerStaticSiteRuntime.IsCleanlyStopped(missing.RootElement));
        values[field] = null;
        using var nil = JsonDocument.Parse(JsonSerializer.Serialize(values));
        Assert.False(DockerStaticSiteRuntime.IsCleanlyStopped(nil.RootElement));
    }

    [Theory]
    [InlineData("null", true)]
    [InlineData("{}", true)]
    [InlineData("{\"20000/tcp\":null}", true)]
    [InlineData("[]", false)]
    [InlineData("{\"20000/tcp\":[]}", false)]
    [InlineData("{\"20000/tcp\":[{\"HostIp\":\"127.0.0.1\",\"HostPort\":\"18088\"}]}", false)]
    public void StoppedInspectionRequiresNoLivePublishedBindings(string json, bool accepted)
    {
        using var ports = JsonDocument.Parse(json);
        Assert.Equal(accepted, SiteRuntimeBridge.HasNoPublishedPorts(ports.RootElement));
    }

    [Fact]
    public void ExistingOnlyStateOpenAndLockNeverRecreateMissingMaintenancePrerequisites()
    {
        var root = Path.Combine(SourceDirectory(), "wd-stopped-read-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        try
        {
            Assert.Throws<InvalidOperationException>(() => new SitePublicationFiles(root, existingOnly: true));
            Assert.Empty(Directory.EnumerateFileSystemEntries(root));
            var files = new SitePublicationFiles(root);
            Assert.Throws<InvalidOperationException>(() => files.Lock(existingOnly: true));
            Assert.False(File.Exists(Path.Combine(root, "publication.lock")));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    private static Dictionary<string, object?> State() => new()
    {
        ["Status"] = "exited", ["Running"] = false, ["Paused"] = false, ["Restarting"] = false,
        ["OOMKilled"] = false, ["Dead"] = false, ["Pid"] = 0, ["ExitCode"] = 0, ["Error"] = "",
        ["StartedAt"] = "2026-01-01T00:00:00Z", ["FinishedAt"] = "2026-01-01T00:01:00Z"
    };

    private static string SourceDirectory([CallerFilePath] string path = "") => Path.GetDirectoryName(path)!;
}
