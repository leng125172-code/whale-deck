using System.Formats.Tar;
using System.Text;
using Microsoft.Extensions.Configuration;
using WhaleDeck.Agent.Services;

namespace WhaleDeck.UnitTests.Agent;

public sealed class ImageBuildTests
{
    private static byte[] Context(string dockerfile, string path = "payload", bool link = false)
    {
        using var bytes = new MemoryStream();
        using (var writer = new TarWriter(bytes, leaveOpen: true))
        {
            using var content = new MemoryStream(Encoding.UTF8.GetBytes(dockerfile));
            writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "Dockerfile") { DataStream = content });
            if (link) writer.WriteEntry(new PaxTarEntry(TarEntryType.SymbolicLink, path) { LinkName = "payload" });
            else writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, path));
        }
        return bytes.ToArray();
    }

    [Theory]
    [InlineData("../outside")]
    [InlineData("/absolute")]
    [InlineData("Dockerfile")]
    [InlineData("nested/.env")]
    [InlineData(".git/config")]
    [InlineData("nested/../Dockerfile")]
    public void UnsafePathsAreRejected(string path) =>
        Assert.Throws<InvalidDataException>(() => DockerEngine.ValidateBuildContext(Context("FROM scratch", path)));

    [Theory]
    [InlineData("FROM ubuntu:latest")]
    [InlineData("COPY file /")]
    [InlineData("# syntax=docker/dockerfile:1\nFROM scratch")]
    [InlineData("FROM scratch\nADD https://example.invalid/item /")]
    [InlineData("FROM scratch\nCOPY --from=external /file /")]
    [InlineData("FROM scratch\nRUN --network=host echo test")]
    public void RejectsUnpinnedOrExternalInputs(string dockerfile) =>
        Assert.Throws<InvalidDataException>(() => DockerEngine.ValidateBuildContext(Context(dockerfile)));

    [Fact]
    public void AllowsDigestPinnedStageAndRejectsLinks()
    {
        var file = "FROM demo@sha256:" + new string('d', 64) + " AS source\nFROM scratch\nCOPY --from=source /payload /";
        DockerEngine.ValidateBuildContext(Context(file));
        Assert.Throws<InvalidDataException>(() => DockerEngine.ValidateBuildContext(Context(file, "link", true)));
    }

    [Fact]
    public async Task OnlyConfiguredRecipesAreVisibleAndUnknownRecipesCannotCreatePlans()
    {
        var dir = Directory.CreateTempSubdirectory("wd-recipe-");
        try
        {
            var hash = new string('a', 64);
            var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Agent:ImageBuilds:demo"] = hash,
                ["Agent:ImageBuilds:../other"] = hash,
                ["Agent:ImageBuilds:broken"] = "not-a-hash",
                ["Agent:PlanDirectory"] = Path.Join(dir.FullName, "plans"),
                ["Agent:OperationDirectory"] = Path.Join(dir.FullName, "operations"),
                ["Agent:MaintenanceStatusPath"] = Path.Join(dir.FullName, "status"),
                ["Agent:ResourceRegistryFile"] = Path.Join(dir.FullName, "registry")
            }).Build();
            var store = new OperationStore(config);
            var coordinator = new OperationCoordinator(store, Microsoft.Extensions.Logging.Abstractions.NullLogger<OperationCoordinator>.Instance);
            using var engine = new DockerEngine(new(config), store, new(config), config, coordinator);
            var recipe = Assert.Single(engine.BuildRecipes().Resources);
            Assert.Equal("build:demo:" + hash, recipe.ResourceId);
            var options = new Dictionary<string, string> { ["target"] = "demo:v1" };
            await Assert.ThrowsAsync<InvalidOperationException>(() => engine.PlanAsync("build:other:" + hash, "image-build", options, default));
            options["path"] = "other.tar";
            await Assert.ThrowsAsync<InvalidOperationException>(() => engine.PlanAsync(recipe.ResourceId, "image-build", options, default));
            options.Remove("path");
            options["target"] = "whaledeck-api:v1";
            await Assert.ThrowsAsync<InvalidOperationException>(() => engine.PlanAsync(recipe.ResourceId, "image-build", options, default));

            options["target"] = "demo:v1";
            var queued = await engine.RunActionAsync(recipe.ResourceId, "image-build", options, "unknown", "job", "key", default);
            Assert.Equal(WhaleDeck.Contracts.Agent.V1.OperationState.Queued, queued.State);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            while (store.Get(queued.OperationId)?.State != WhaleDeck.Contracts.Agent.V1.OperationState.Failed)
                await Task.Delay(10, timeout.Token);
            var replay = await engine.RunActionAsync(recipe.ResourceId, "image-build", options, "unknown", "job", "key", default);
            Assert.Equal(queued.OperationId, replay.OperationId);
            Assert.Equal("IMAGE_BUILD_PLAN_REJECTED", replay.ErrorCode);
            Assert.Empty(replay.ResultJson);
        }
        finally { dir.Delete(true); }
    }
}
