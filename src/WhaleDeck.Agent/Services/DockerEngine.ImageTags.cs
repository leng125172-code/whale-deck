using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Docker.DotNet;
using Docker.DotNet.Models;

namespace WhaleDeck.Agent.Services;

public sealed partial class DockerEngine
{
    private readonly SemaphoreSlim _imageWrites = new(1, 1);

    internal sealed class TagInUseException() : InvalidOperationException("The target tag is already in use.");
    internal sealed class TagSourceException() : InvalidOperationException("Source image is missing or protected.");

    internal sealed record LocalImageTag(string Id, string Repo, string Tag)
    {
        public string Reference => $"{Repo}:{Tag}";
    }

    internal static LocalImageTag ParseImageTag(string resourceId, IReadOnlyDictionary<string, string> parameters)
    {
        if (!Regex.IsMatch(resourceId, @"\Aimage:sha256:[a-f0-9]{64}\z", RegexOptions.CultureInvariant) ||
            parameters.Count != 1 || !parameters.TryGetValue("target", out var target) ||
            string.IsNullOrWhiteSpace(target) || target.Length > 255)
            throw new InvalidOperationException("An image ID and one explicit target tag are required.");
        return ParseTargetTag(resourceId["image:".Length..], target);
    }

    private static LocalImageTag ParseTargetTag(string id, string target)
    {
        ValidateImage(target);
        var (repo, tag) = SplitImage(target);
        if (target != $"{repo}:{tag}" || !Regex.IsMatch(tag, @"\A[A-Za-z0-9_][A-Za-z0-9_.-]{0,127}\z") ||
            repo.Split('/').Any(part => IsProtectedDockerResourceName(part) ||
                !Regex.IsMatch(part, @"\A[a-z0-9]+(?:(?:[._]|__|-+)[a-z0-9]+)*\z", RegexOptions.NonBacktracking)))
            throw new InvalidOperationException("Invalid or reserved local image tag.");
        return new(id, repo, tag);
    }

    internal static bool TagProtected(ImagesListResponse source) =>
        ImageCleanupPlan.Protected(source) ||
        source.RepoTags?.Any(tag => tag.Split('/').Any(IsProtectedDockerResourceName)) == true;

    internal bool ProtectedImageUser(ContainerListResponse container) =>
        _registry.IsProtectedContainer(container.ID, container.Labels) ||
        container.Names?.Any(name => _registry.IsProtectedContainer(name, container.Labels)) == true;

    private async Task<LocalImageTag> CheckImageTagAsync(string resourceId, IReadOnlyDictionary<string, string> parameters,
        CancellationToken token)
    {
        var target = ParseImageTag(resourceId, parameters);
        var source = (await ListImagesAsync(token)).SingleOrDefault(item => item.ID == target.Id);
        if (source is null || TagProtected(source) ||
            (await ListContainersAsync(true, token)).Any(container => container.ImageID == target.Id && ProtectedImageUser(container)))
            throw new TagSourceException();
        await RequireUnusedTagAsync(target.Reference, token);
        return target;
    }

    private async Task RequireUnusedTagAsync(string reference, CancellationToken token)
    {
        // Docker resolves aliases such as docker.io/library/alpine and alpine.
        try { await _client.Images.InspectImageAsync(reference, token); }
        catch (DockerApiException error) when (error.StatusCode == HttpStatusCode.NotFound) { return; }
        throw new TagInUseException();
    }

    private async Task<string> AddImageTagAsync(string resourceId, IReadOnlyDictionary<string, string> parameters,
        CancellationToken token)
    {
        var target = await CheckImageTagAsync(resourceId, parameters, token);
        await _client.Images.TagImageAsync(target.Id, new ImageTagParameters { RepositoryName = target.Repo, Tag = target.Tag, Force = false }, token);
        var saved = await _client.Images.InspectImageAsync(target.Reference, token);
        if (saved.ID != target.Id) throw new InvalidOperationException("Docker did not confirm the tag.");
        return JsonSerializer.Serialize(new { imageId = target.Id, target = target.Reference });
    }
}
