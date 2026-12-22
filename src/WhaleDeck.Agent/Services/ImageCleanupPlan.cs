using System.Globalization;
using System.Text.RegularExpressions;
using Docker.DotNet.Models;
using WhaleDeck.Contracts.Applications;

namespace WhaleDeck.Agent.Services;

internal sealed record ImageCleanupPlan(string[] Ids, long UpperBound,
    int Bundled, int Marked, int Referenced, int Named)
{
    internal int Retained => Bundled + Marked + Referenced + Named;

    internal string PreviewWarning()
    {
        var reasons = new List<string>();
        if (Bundled > 0) reasons.Add($"内置应用需要 {Bundled} 个");
        if (Marked > 0) reasons.Add($"标记保留 {Marked} 个");
        if (Referenced > 0) reasons.Add($"容器引用 {Referenced} 个");
        if (Named > 0) reasons.Add($"带标签或仓库摘要 {Named} 个");
        var summary = Retained == 0 ? "" : $"保留 {Retained} 个（{string.Join("，", reasons)}）。";
        return $"待清理 {Ids.Length} 个。{summary}不清理数据卷和构建缓存，也不递归删除父镜像。";
    }

    internal string Fingerprint => "dangling-v1:" + UpperBound.ToString(CultureInfo.InvariantCulture) + ":" + string.Join(',', Ids);

    internal static void Validate(IReadOnlyDictionary<string, string> parameters)
    {
        if (parameters.Count != 2 || parameters.GetValueOrDefault("images") != "true" ||
            parameters.GetValueOrDefault("volumes") != "false")
            throw new InvalidOperationException("Image cleanup requires images=true and volumes=false.");
    }

    internal static bool Protected(ImagesListResponse image) =>
        IsBundled(image) || HasRetentionLabel(image);

    private static bool IsBundled(ImagesListResponse image) =>
        BundledApplications.All.Any(app => app.Image == image.ID);

    private static bool HasRetentionLabel(ImagesListResponse image) =>
        image.Labels?.Any(label => label.Key is "io.whaledeck.protected" or "io.whaledeck.retain" or "io.whaledeck.keep"
            && !string.Equals(label.Value, "false", StringComparison.OrdinalIgnoreCase)) == true;

    internal static ImageCleanupPlan Select(IEnumerable<ImagesListResponse> dangling, IEnumerable<ContainerListResponse> containers)
    {
        var busy = containers.Select(item => item.ImageID).ToHashSet(StringComparer.Ordinal);
        if (busy.Any(id => !ValidId(id))) throw new InvalidOperationException("Container image identity unavailable.");
        var candidates = new SortedDictionary<string, long>(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        int bundled = 0, marked = 0, referenced = 0, named = 0;
        foreach (var image in dangling)
        {
            if (!ValidId(image.ID) || image.Size < 0 || !seen.Add(image.ID))
                throw new InvalidOperationException("Invalid or duplicate image inventory.");
            // Count each image once, even when a bundled image also has a container.
            if (IsBundled(image)) bundled++;
            else if (HasRetentionLabel(image)) marked++;
            else if (busy.Contains(image.ID) || image.Containers > 0) referenced++;
            else if (image.RepoTags?.Any(tag => tag != "<none>:<none>") == true ||
                     image.RepoDigests?.Any(digest => digest != "<none>@<none>") == true) named++;
            else candidates.Add(image.ID, image.Size);
        }
        return new(candidates.Keys.ToArray(), candidates.Values.Sum(), bundled, marked, referenced, named);
    }

    private static bool ValidId(string? value) =>
        value is { Length: 71 } && Regex.IsMatch(value, @"\Asha256:[a-f0-9]{64}\z", RegexOptions.CultureInvariant);
}
