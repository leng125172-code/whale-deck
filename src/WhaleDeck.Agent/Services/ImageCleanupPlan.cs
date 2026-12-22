using System.Globalization;
using System.Text.RegularExpressions;
using Docker.DotNet.Models;
using WhaleDeck.Contracts.Applications;

namespace WhaleDeck.Agent.Services;

internal sealed record ImageCleanupPlan(string[] Ids, long UpperBound, int Retained)
{
    internal string Fingerprint => "dangling-v1:" + UpperBound.ToString(CultureInfo.InvariantCulture) + ":" + string.Join(',', Ids);

    internal static void Validate(IReadOnlyDictionary<string, string> parameters)
    {
        if (parameters.Count != 2 || parameters.GetValueOrDefault("images") != "true" ||
            parameters.GetValueOrDefault("volumes") != "false")
            throw new InvalidOperationException("Image cleanup requires images=true and volumes=false.");
    }

    internal static bool Protected(ImagesListResponse image) =>
        BundledApplications.All.Any(app => app.Image == image.ID) ||
        image.Labels?.Any(label => label.Key is "io.whaledeck.protected" or "io.whaledeck.retain" or "io.whaledeck.keep"
            && !string.Equals(label.Value, "false", StringComparison.OrdinalIgnoreCase)) == true;

    internal static ImageCleanupPlan Select(IEnumerable<ImagesListResponse> dangling, IEnumerable<ContainerListResponse> containers)
    {
        var busy = containers.Select(item => item.ImageID).ToHashSet(StringComparer.Ordinal);
        if (busy.Any(id => !ValidId(id))) throw new InvalidOperationException("Container image identity unavailable.");
        var candidates = new SortedDictionary<string, long>(StringComparer.Ordinal);
        var retained = 0;
        foreach (var image in dangling)
        {
            if (!ValidId(image.ID) || image.Size < 0) throw new InvalidOperationException("Invalid image inventory.");
            if (Protected(image) || busy.Contains(image.ID) || image.Containers > 0 ||
                image.RepoTags?.Any(tag => tag != "<none>:<none>") == true ||
                image.RepoDigests?.Any(digest => digest != "<none>@<none>") == true)
            {
                retained++;
                continue;
            }
            candidates.Add(image.ID, image.Size);
        }
        return new(candidates.Keys.ToArray(), candidates.Values.Sum(), retained);
    }

    private static bool ValidId(string? value) =>
        value is { Length: 71 } && Regex.IsMatch(value, @"\Asha256:[a-f0-9]{64}\z", RegexOptions.CultureInvariant);
}
