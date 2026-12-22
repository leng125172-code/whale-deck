using System.Text.Json;
using System.Text.RegularExpressions;
using Docker.DotNet;
using Docker.DotNet.Models;
using WhaleDeck.Contracts.Agent.V1;

namespace WhaleDeck.Agent.Services;

internal static class ImageUpdateCheck
{
    // A tag can refer to an OCI index. Compare repository digests, never the local image config ID.
    internal static async Task<ImageUpdateResponse> ReadAsync(ImageUpdateRequest request,
        Func<string, bool, CancellationToken, Task<ImageInspectResponse>> inspect, HttpClient daemon, CancellationToken token)
    {
        DockerEngine.LocalImageTag tag;
        try
        {
            tag = DockerEngine.ParseImageTag(request.ResourceId, new Dictionary<string, string> { ["target"] = request.Reference });
        }
        catch (InvalidOperationException) { return new() { Status = "Unsupported" }; }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(25));
        try
        {
            var local = Find(await inspect(tag.Reference, false, timeout.Token), tag);
            if (local is null) return new() { Status = "LocalChanged" };
            if (local.Length == 0) return new() { Status = "NoBaseline" };
            using var response = await daemon.GetAsync($"http://localhost/distribution/{tag.Reference}/json", timeout.Token);
            response.EnsureSuccessStatusCode();
            using var payload = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(timeout.Token));
            var root = payload.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("Descriptor", out var descriptor) ||
                descriptor.ValueKind != JsonValueKind.Object || !descriptor.TryGetProperty("digest", out var value) ||
                value.ValueKind != JsonValueKind.String || value.GetString() is not { } digest || !Valid(digest))
                return new() { Status = "Unavailable" };
            var current = Find(await inspect(tag.Reference, false, timeout.Token), tag);
            if (current is null || !local.SequenceEqual(current)) return new() { Status = "LocalChanged" };
            var result = new ImageUpdateResponse
            {
                Status = local.Contains(digest, StringComparer.Ordinal) ? "Current" : "Changed",
                RemoteDigest = digest
            };
            result.LocalDigests.AddRange(local);
            return result;
        }
        catch (DockerApiException error) when (error.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return new() { Status = "LocalChanged" };
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { return new() { Status = "Unavailable" }; }
        catch (Exception error) when (error is HttpRequestException or IOException or JsonException or DockerApiException)
        {
            return new() { Status = "Unavailable" };
        }
    }

    private static string[]? Find(ImageInspectResponse image, DockerEngine.LocalImageTag tag)
    {
        if (image.ID != tag.Id || image.RepoTags?.Contains(tag.Reference) != true) return null;
        var repository = Canonical(tag.Repo);
        return (image.RepoDigests ?? []).Select(item => item.Split('@'))
            .Where(parts => parts.Length == 2 && Canonical(parts[0]) == repository && Valid(parts[1]))
            .Select(parts => parts[1]).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
    }

    private static string Canonical(string name)
    {
        var slash = name.IndexOf('/');
        if (slash < 0) return "docker.io/library/" + name;
        if (name.StartsWith("docker.io/", StringComparison.Ordinal))
        {
            var path = name["docker.io/".Length..];
            return path.Contains('/') ? name : "docker.io/library/" + path;
        }
        return name.AsSpan(0, slash).Contains('.') ? name : "docker.io/" + name;
    }

    private static bool Valid(string digest) => Regex.IsMatch(digest, @"\Asha256:[a-f0-9]{64}\z", RegexOptions.CultureInvariant);
}
