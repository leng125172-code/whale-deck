using Docker.DotNet.Models;
using Microsoft.Extensions.Configuration;
using WhaleDeck.Agent.Services;
using WhaleDeck.Contracts.Applications;

namespace WhaleDeck.UnitTests.Agent;

public sealed class ImageCleanupTests
{
    private static string Id(char suffix) => "sha256:" + new string(suffix, 64);
    private static ImagesListResponse Image(char id) => new() { ID = Id(id), Size = 42, Containers = -1 };
    private static Dictionary<string, string> Options() => new() { ["images"] = "true", ["volumes"] = "false" };

    [Theory]
    [InlineData("true", "true")]
    [InlineData("false", "true")]
    [InlineData("yes", "false")]
    [InlineData("false", "false")]
    [InlineData("true", "")]
    public void CleanupCannotImplicitlySelectImagesOrVolumes(string images, string volumes)
    {
        var options = new Dictionary<string, string> { ["images"] = images, ["volumes"] = volumes };
        Assert.Throws<InvalidOperationException>(() => ImageCleanupPlan.Validate(options));
        Assert.Throws<InvalidOperationException>(() => ImageCleanupPlan.Validate(new Dictionary<string, string>()));
    }

    [Fact]
    public void RetainsTaggedPinnedBundledProtectedAndStoppedContainerImages()
    {
        var tagged = Image('a'); tagged.RepoTags = ["repo:release"];
        var pinned = Image('b'); pinned.RepoDigests = ["repo@" + Id('a')];
        var keep = Image('c'); keep.Labels = new Dictionary<string, string> { ["io.whaledeck.protected"] = "true" };
        var retained = Image('d'); retained.Labels = new Dictionary<string, string> { ["io.whaledeck.retain"] = "1" };
        var bundled = BundledApplications.All.Select(app => new ImagesListResponse { ID = app.Image });
        var selection = ImageCleanupPlan.Select([tagged, pinned, keep, retained, Image('e'), Image('f'), ..bundled],
            [new() { ImageID = Id('e'), State = "exited" }]);
        Assert.Equal(Id('f'), Assert.Single(selection.Ids));
        Assert.Equal(42, selection.UpperBound);
        Assert.Equal(5 + BundledApplications.All.Count, selection.Retained);
    }

    [Fact]
    public void ReplacingAnImageWithOneOfTheSameSizeInvalidatesConfirmation()
    {
        var planned = ImageCleanupPlan.Select([Image('b'), Image('a')], []);
        Assert.Equal(planned.Fingerprint, ImageCleanupPlan.Select([Image('a'), Image('b')], []).Fingerprint);
        Assert.NotEqual(planned.Fingerprint, ImageCleanupPlan.Select([Image('a'), Image('c')], []).Fingerprint);
        Assert.Throws<InvalidOperationException>(() => ImageCleanupPlan.Select([Image('z')], []));
        Assert.Throws<InvalidOperationException>(() => ImageCleanupPlan.Select([Image('a')], [new()]));
    }

    [Fact]
    public async Task ReadOnlyPreviewOnLiveEngineWhenEnabled()
    {
        if (Environment.GetEnvironmentVariable("WHALEDECK_TEST_DOCKER_USAGE") != "1") return;
        var folder = Directory.CreateTempSubdirectory("wd-cleanup-preview-");
        try
        {
            var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
                { ["Agent:PlanDirectory"] = folder.FullName }).Build();
            using var engine = new DockerEngine(null!, null!, new PlanStore(config));
            var preview = await engine.PlanAsync("", "prune", Options(), default);
            Assert.NotEmpty(preview.PlanHash);
            Assert.Single(preview.Warnings);
            Assert.All(preview.Changes.Skip(1), item => Assert.Matches("^sha256:[0-9a-f]{64}$", item));
        }
        finally { folder.Delete(true); }
    }
}
