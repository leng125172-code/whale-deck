using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using WhaleDeck.Agent.Services;
using WhaleDeck.Agent.Sites;

namespace WhaleDeck.UnitTests.Agent;

[SupportedOSPlatform("linux")]
public sealed class RegisteredSiteContentTests
{
    [Fact]
    public void OpenedRootMatchesManagedLayoutAndItsFingerprintSurvivesOrdinaryContentUpdates()
    {
        using var fixture = new Fixture(); using var content = fixture.Open();
        var fingerprint = content.Fingerprint;
        Directory.CreateDirectory(Path.Combine(content.Path, Guid.NewGuid().ToString("N")));
        File.WriteAllText(Path.Combine(content.Path, "ordinary-content.txt"), "synthetic");
        content.RequireCurrent(); content.RequireReadable(fixture.User);
        using var fresh = fixture.Open(); Assert.Equal(fingerprint, fresh.Fingerprint);
        Assert.Equal(fixture.Sites, content.Path);
        Assert.Throws<InvalidOperationException>(() => content.RequireMountedIdentity("wrong\n"));
    }

    [Fact]
    public void ExplicitRegisteredSharedGroupAndSetgidRemainUsableAndPermissionChangesStayFenced()
    {
        using var fixture = new Fixture();
        File.SetUnixFileMode(fixture.Sites, Private | UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute | UnixFileMode.SetGroup);
        using var content = fixture.Open(); content.RequireReadable(fixture.User); content.RequireCurrent();
        using var fresh = fixture.Open(); Assert.Equal(content.Fingerprint, fresh.Fingerprint);
        File.SetUnixFileMode(fixture.Sites, Private); Assert.Throws<InvalidOperationException>(content.RequireCurrent);
    }

    [Fact]
    public void AReplacedDirectoryOrMissingMountCannotBeSilentlyAdopted()
    {
        using var fixture = new Fixture(); using var original = fixture.Open();
        Directory.Move(fixture.Sites, fixture.Sites + ".retained");
        Assert.Throws<InvalidOperationException>(original.RequireCurrent);
        Directory.CreateDirectory(fixture.Sites, Private); using var replacement = fixture.Open();
        Assert.NotEqual(original.Fingerprint, replacement.Fingerprint);
        Assert.Throws<InvalidOperationException>(original.RequireCurrent);
    }

    [Fact]
    public void PolicyRevocationAndUnexpectedNewFieldsFailClosed()
    {
        using var fixture = new Fixture(); using var content = fixture.Open();
        fixture.WriteRoots(actions: ["files-stat", "files-download"]);
        Assert.Throws<InvalidOperationException>(content.RequireCurrent);
        Assert.Throws<InvalidOperationException>(() => fixture.Open());
        fixture.WriteRoots();
        File.WriteAllText(fixture.Roots, File.ReadAllText(fixture.Roots).Replace("\"type\":\"FileRoot\"", "\"extraPolicy\":true,\"type\":\"FileRoot\"", StringComparison.Ordinal));
        Assert.Throws<InvalidOperationException>(() => fixture.Open());
    }

    [Theory]
    [InlineData("directory")]
    [InlineData("metadata")]
    [InlineData("ancestor")]
    public void SymlinkAliasesAreRejected(string kind)
    {
        using var fixture = new Fixture();
        if (kind == "directory")
        {
            Directory.Move(fixture.Sites, fixture.Sites + ".real"); Directory.CreateSymbolicLink(fixture.Sites, fixture.Sites + ".real");
        }
        else if (kind == "metadata")
        {
            File.Move(fixture.Roots, fixture.Roots + ".real"); File.CreateSymbolicLink(fixture.Roots, fixture.Roots + ".real");
        }
        else
        {
            Directory.Move(fixture.Data, fixture.Data + ".real"); Directory.CreateSymbolicLink(fixture.Data, fixture.Data + ".real");
        }
        Assert.Throws<InvalidOperationException>(() => fixture.Open());
    }

    [Fact]
    public void OwnerDriftAndWorldWritableRootsOrWritableMetadataAreRejected()
    {
        using var fixture = new Fixture();
        fixture.WriteRoots(owner: SitePublicationFiles.EffectiveUserId + 1);
        Assert.Throws<InvalidOperationException>(() => fixture.Open()); fixture.WriteRoots();
        File.SetUnixFileMode(fixture.Sites, Private | UnixFileMode.OtherWrite);
        Assert.Throws<InvalidOperationException>(() => fixture.Open()); File.SetUnixFileMode(fixture.Sites, Private);
        File.SetUnixFileMode(fixture.Roots, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupWrite);
        Assert.Throws<InvalidOperationException>(() => fixture.Open());
        File.SetUnixFileMode(fixture.Roots, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.SetUser);
        Assert.Throws<InvalidOperationException>(() => fixture.Open());
    }

    [Fact]
    public void ManagedRootMismatchPeerOverlapAndDuplicateJsonKeysAreRejected()
    {
        using var fixture = new Fixture();
        fixture.WriteRoots(path: fixture.Data + "/other"); Assert.Throws<InvalidOperationException>(() => fixture.Open());
        fixture.WriteRoots(peer: fixture.Sites + "/nested"); Assert.Throws<InvalidOperationException>(() => fixture.Open());
        fixture.WriteRoots(); File.WriteAllText(fixture.Managed, File.ReadAllText(fixture.Managed).Replace("\"schemaVersion\":1", "\"schemaVersion\":1,\"schemaVersion\":1", StringComparison.Ordinal));
        Assert.Throws<InvalidOperationException>(() => fixture.Open());
    }

    [Fact]
    public void RuntimeAndCoreResourceOverlapsAreDeniedButSiblingStateIsAllowed()
    {
        using var fixture = new Fixture(); using var content = fixture.Open();
        var file = Path.Combine(fixture.Root, "resources.json");
        File.WriteAllText(file, JsonSerializer.Serialize(new[] { new RegisteredResource("core", "GitRepository", "core", "CriticalData", fixture.Sites) }));
        var registry = new ResourceRegistry(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Agent:ResourceRegistryFile"] = file }).Build());
        Assert.Throws<InvalidOperationException>(() => content.RequireSeparateFrom(registry, fixture.Root + "/runtime"));
        File.WriteAllText(file, "[]"); registry = new(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Agent:ResourceRegistryFile"] = file }).Build());
        content.RequireSeparateFrom(registry, fixture.Root + "/runtime");
        Assert.Throws<InvalidOperationException>(() => content.RequireSeparateFrom(registry, fixture.Data));
    }

    [Fact]
    public void ProductionMetadataOwnerDefaultsToRootAndAnExplicitQaOwnerDoesNotChangeThatDefault()
    {
        using var fixture = new Fixture();
        Assert.NotEqual(0u, SitePublicationFiles.EffectiveUserId);
        Assert.Throws<InvalidOperationException>(() => RegisteredSiteContent.Open(fixture.Roots, fixture.Managed));
        using var content = fixture.Open(); content.RequireCurrent();
        content.Dispose(); Assert.Throws<InvalidOperationException>(content.RequireCurrent);
    }

    [Fact]
    public void AnOpenedRootRefusesLaterPermissionDriftAndAnUnreadableRuntimeIdentity()
    {
        using var fixture = new Fixture(); using var content = fixture.Open();
        Assert.Throws<InvalidOperationException>(() => content.RequireReadable("0:0"));
        File.SetUnixFileMode(fixture.Sites, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        Assert.Throws<InvalidOperationException>(content.RequireCurrent);
    }

    [Fact]
    public void ExecuteOnlyManagedAncestorDoesNotRequireDirectoryListingPermission()
    {
        using var fixture = new Fixture();
        File.SetUnixFileMode(fixture.Data, UnixFileMode.UserExecute);
        try
        {
            using var content = fixture.Open();
            content.RequireReadable(fixture.User);
            content.RequireCurrent();
            using var replay = fixture.Open();
            Assert.Equal(content.Fingerprint, replay.Fingerprint);
            Assert.Equal(UnixFileMode.UserExecute, File.GetUnixFileMode(fixture.Data));
        }
        finally { File.SetUnixFileMode(fixture.Data, Private); }
    }

    [Fact]
    public void PathTraversalDoesNotAuthorizeAnUnreadableContentDirectory()
    {
        using var fixture = new Fixture();
        File.SetUnixFileMode(fixture.Data, UnixFileMode.UserExecute);
        File.SetUnixFileMode(fixture.Sites, UnixFileMode.UserExecute);
        try
        {
            using var content = fixture.Open();
            var denied = Assert.Throws<InvalidOperationException>(() => content.RequireReadable(fixture.User));
            Assert.Equal("SITE_CONTENT_RUNTIME_UNREADABLE", denied.Message);
            Assert.Equal(UnixFileMode.UserExecute, File.GetUnixFileMode(fixture.Sites));
        }
        finally
        {
            File.SetUnixFileMode(fixture.Data, Private);
            File.SetUnixFileMode(fixture.Sites, Private);
        }
    }

    private const UnixFileMode Private = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
    private static string SourceDirectory([CallerFilePath] string file = "") => Path.GetDirectoryName(file)!;
    private sealed class Fixture : IDisposable
    {
        internal string Root { get; } = Path.Combine(SourceDirectory(), "site-content." + Guid.NewGuid().ToString("N"));
        internal string Data => Path.Combine(Root, "data");
        internal string Sites => Path.Combine(Data, "sites");
        internal string Roots => Path.Combine(Root, "file-roots.json");
        internal string Managed => Path.Combine(Root, "managed-paths.json");
        internal string User { get; } = SitePublicationFiles.EffectiveUserId + ":" + GetGid();
        internal Fixture()
        {
            Directory.CreateDirectory(Root, Private); Directory.CreateDirectory(Data, Private); Directory.CreateDirectory(Sites, Private);
            File.WriteAllText(Managed, JsonSerializer.Serialize(new { schemaVersion = 1, dataRoot = Data }));
            File.SetUnixFileMode(Managed, UnixFileMode.UserRead | UnixFileMode.UserWrite); WriteRoots();
        }
        internal void WriteRoots(string? path = null, string? peer = null, string[]? actions = null, uint? owner = null)
        {
            var entries = new List<object> { new { id = RegisteredSiteContent.RootId, type = "FileRoot", externalId = "网站文件",
                protectionLevel = "Managed", path = path ?? Sites, ownerUid = owner ?? SitePublicationFiles.EffectiveUserId, ownerGid = GetGid(),
                allowedActions = actions ?? ["files-stat", "files-download", "files-upload"] } };
            if (peer is not null) entries.Add(new { id = "peer", path = peer });
            File.WriteAllText(Roots, JsonSerializer.Serialize(entries)); File.SetUnixFileMode(Roots, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        internal RegisteredSiteContent Open() => RegisteredSiteContent.Open(Roots, Managed, SitePublicationFiles.EffectiveUserId);
        public void Dispose() => Directory.Delete(Root, recursive: true);
    }
    [DllImport("libc", EntryPoint = "getegid")] private static extern uint GetGid();
}
