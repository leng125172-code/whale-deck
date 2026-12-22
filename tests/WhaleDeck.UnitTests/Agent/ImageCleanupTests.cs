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
    public void PreviewExplainsEachRetainedImageOnceAndHidesItsIdentity()
    {
        var bundled = new ImagesListResponse { ID = BundledApplications.Purchase.Image, Containers = 1 };
        var marked = Image('a');
        marked.Labels = new Dictionary<string, string> { ["io.whaledeck.keep"] = "true" };
        marked.Containers = 2;
        var named = Image('b');
        named.RepoTags = ["private:tag"];
        named.RepoDigests = ["private@" + Id('c')];
        var plan = ImageCleanupPlan.Select([bundled, marked, named, Image('c'), Image('d')],
            [new() { ImageID = Id('c'), State = "exited" }]);
        Assert.Equal(4, plan.Retained);
        Assert.Equal(Id('d'), Assert.Single(plan.Ids));
        Assert.Equal("待清理 1 个。保留 4 个（内置应用需要 1 个，标记保留 1 个，容器引用 1 个，带标签或仓库摘要 1 个）。不清理数据卷和构建缓存，也不递归删除父镜像。",
            plan.PreviewWarning());
        Assert.DoesNotContain("保留", ImageCleanupPlan.Select([], []).PreviewWarning());
    }

    [Fact]
    public void ContradictoryRowsCannotPutARetainedImageOnTheDeletionList()
    {
        var retained = Image('a');
        retained.Containers = 1;
        Assert.Throws<InvalidOperationException>(() => ImageCleanupPlan.Select([Image('a'), retained], []));
        Assert.Throws<InvalidOperationException>(() => ImageCleanupPlan.Select([retained, Image('a')], []));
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
            Assert.Contains("待清理", Assert.Single(preview.Warnings));
            foreach (var app in BundledApplications.All) Assert.DoesNotContain(app.Image, preview.Changes);
            Assert.All(preview.Changes.Skip(1), item => Assert.Matches("^sha256:[0-9a-f]{64}$", item));
        }
        finally { folder.Delete(true); }
    }
}
