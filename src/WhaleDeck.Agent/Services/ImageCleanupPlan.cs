using System.Collections.Frozen;
using System.Globalization;
using System.Text.RegularExpressions;
using Docker.DotNet.Models;
using WhaleDeck.Contracts.Applications;

namespace WhaleDeck.Agent.Services;

internal sealed record ImageCleanupPlan(string[] Ids, long UpperBound,
    int Bundled, int Ide, int Marked, int Referenced, int Named)
{
    internal int Retained => Bundled + Ide + Marked + Referenced + Named;

    internal string PreviewWarning()
    {
        var reasons = new List<string>();
        if (Bundled > 0) reasons.Add($"内置应用需要 {Bundled} 个");
        if (Ide > 0) reasons.Add($"开发环境需要 {Ide} 个");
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

    // Keep in sync with the Runner's APPROVED_IMAGES. Imported OCI images may have no Docker name.
    internal static readonly FrozenSet<string> IdeImages = new[]
    {
        "sha256:d79d40986afbbfc859d9879536f3e22f03135b69886d378b54067ab3a5d50d1f",
        "sha256:a11b7a72ac9ab85c844d04bab1aa9dff8467d1ad2236cb78216e90c0c6802ae8",
        "sha256:3aea9039bf65db1139e30795840422850bc461e50767f1bee927a2f162cb28da",
        "sha256:b983699e50e3dfb70a9a69202a257f9729c13c45d1fadeb790b4f5da99796b17",
        "sha256:9569d0f664e3f897efea29c4cf90ee41fdbc514016939d0ed5515a06603eadef",
    }.ToFrozenSet(StringComparer.Ordinal);

    internal static bool Protected(ImagesListResponse image) =>
        IsBundled(image) || IdeImages.Contains(image.ID) || HasRetentionLabel(image);

    private static bool IsBundled(ImagesListResponse image) =>
        BundledApplications.All.Any(app => app.Image == image.ID);

    private static bool HasRetentionLabel(ImagesListResponse image) =>
        image.Labels?.Any(label => label.Key is "io.whaledeck.protected" or "io.whaledeck.retain" or "io.whaledeck.keep"
            && !string.Equals(label.Value, "false", StringComparison.OrdinalIgnoreCase)) == true;

    private static bool NamedImage(ImagesListResponse image) =>
        image.RepoTags?.Any(tag => tag != "<none>:<none>") == true ||
        image.RepoDigests?.Any(digest => digest != "<none>@<none>") == true;

    internal static ImageCleanupPlan Select(IEnumerable<ImagesListResponse> dangling,
        IEnumerable<ImagesListResponse> inventory, IEnumerable<ContainerListResponse> containers)
    {
        // Docker can omit aliases from the dangling response even when the same ID has active tags.
        var all = new Dictionary<string, ImagesListResponse>(StringComparer.Ordinal);
        foreach (var item in inventory)
            if (!ValidId(item.ID) || item.Size < 0 || !all.TryAdd(item.ID, item))
                throw new InvalidOperationException("Invalid or duplicate image inventory.");

        var busy = containers.Select(item => item.ImageID).ToHashSet(StringComparer.Ordinal);
        if (busy.Any(id => !ValidId(id))) throw new InvalidOperationException("Container image identity unavailable.");
        var candidates = new SortedDictionary<string, long>(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        int bundled = 0, ide = 0, marked = 0, referenced = 0, named = 0;
        foreach (var image in dangling)
        {
            if (!ValidId(image.ID) || image.Size < 0 || !seen.Add(image.ID))
                throw new InvalidOperationException("Invalid or duplicate image inventory.");
            if (!all.TryGetValue(image.ID, out var current))
                throw new InvalidOperationException("Image missing from the current inventory.");
            // Count each image once, even when a bundled image also has a container.
            if (IsBundled(image)) bundled++;
            else if (IdeImages.Contains(image.ID)) ide++;
            else if (HasRetentionLabel(image) || HasRetentionLabel(current)) marked++;
            else if (busy.Contains(image.ID) || image.Containers > 0 || current.Containers > 0) referenced++;
            else if (NamedImage(image) || NamedImage(current)) named++;
            else candidates.Add(image.ID, image.Size);
        }
        return new(candidates.Keys.ToArray(), candidates.Values.Sum(), bundled, ide, marked, referenced, named);
    }

    private static bool ValidId(string? value) =>
        value is { Length: 71 } && Regex.IsMatch(value, @"\Asha256:[a-f0-9]{64}\z", RegexOptions.CultureInvariant);
}
