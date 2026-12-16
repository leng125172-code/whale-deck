using System.Text.Json.Nodes;
using WhaleDeck.Agent.Services;

namespace WhaleDeck.UnitTests.Agent;

public sealed class SiteExamplePreviewTests
{
    private static readonly SiteExampleInstall Saved = new(18772, 0.75m, 256);

    [Theory]
    [InlineData("""{"services":{},"apply":true}""", true)]
    [InlineData("""{"services":{"app":{"ports":[],"memoryMb":192,"cpus":0.5}}}""", true)]
    [InlineData("""{"environment":{"set":{"BOX_CAPACITY":"23"}}}""", true)]
    [InlineData("""{"services":{"app":{"restartPolicy":"always"}}}""", false)]
    [InlineData("""{"services":{"other":{"cpus":1}}}""", false)]
    [InlineData("""{"services":{},"dependencies":["some-app"]}""", false)]
    [InlineData("""{"environment":{"remove":["BOX_CAPACITY"]}}""", false)]
    [InlineData("""{"environment":{"set":{"OTHER":"test"}}}""", false)]
    [InlineData("""{"environment":{}}""", false)]
    public void DoesNotReplaceGenericChangeListForUnrelatedOperations(string input, bool expected) =>
        Assert.Equal(expected, SiteExampleInstall.IsSettingsEdit(JsonNode.Parse(input)!.AsObject()));

    [Fact]
    public void ShowsOnlyEditedFieldsAndKeepsCapacityPrivate()
    {
        var target = Saved with { Cpus = 1.25m };
        Assert.Equal(["CPU 上限从 0.75 核改为 1.25 核。", "更新每箱件数，具体数值已隐藏。"],
            target.Preview(Saved, true, true));
        Assert.Equal(["更新每箱件数，具体数值已隐藏。"], Saved.Preview(Saved, true, false));
        Assert.Empty(Saved.Preview(Saved, false, false));
    }

    [Fact]
    public void ApplyingEarlierSaveShowsWhichSettingsWillBeUsed()
    {
        Assert.Equal(["使用已保存的配置。本机端口 18772，CPU 上限 0.75 核，内存上限 256 MiB。"],
            Saved.Preview(Saved, false, true));
    }
}
