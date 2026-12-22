using System.Net;
using System.Text.RegularExpressions;
using Docker.DotNet;
using Docker.DotNet.Models;
using Grpc.Core;
using WhaleDeck.Contracts.Agent.V1;

namespace WhaleDeck.Agent.Services;

public sealed partial class DockerEngine
{
    internal async Task<LocalImageDetails> ReadLocalImageAsync(string resourceId, CancellationToken token)
    {
        if (!Regex.IsMatch(resourceId, @"\Aimage:sha256:[a-f0-9]{64}\z"))
            throw new RpcException(new Status(StatusCode.InvalidArgument, "IMAGE_ID_INVALID"));
        var id = resourceId["image:".Length..];
        ImageInspectResponse image;
        try { image = await _client.Images.InspectImageAsync(id, token); }
        catch (DockerApiException error) when (error.StatusCode == HttpStatusCode.NotFound)
        {
            throw new RpcException(new Status(StatusCode.NotFound, "IMAGE_NOT_FOUND"));
        }
        if (image.ID != id)
            throw new RpcException(new Status(StatusCode.FailedPrecondition, "IMAGE_ID_CHANGED"));

        var response = new LocalImageDetails
        {
            ImageId = id, OperatingSystem = image.Os ?? "", Architecture = image.Architecture ?? ""
        };
        response.Tags.Add(References(image.RepoTags));
        response.RepoDigests.Add(References(image.RepoDigests));
        var containers = await ListContainersAsync(true, token);
        foreach (var item in containers.Where(item => item.ImageID == id).OrderBy(item => item.ID, StringComparer.Ordinal))
        {
            var name = item.Names?.FirstOrDefault()?.TrimStart('/');
            response.Containers.Add(new ImageContainerReference
            {
                Id = item.ID, Name = string.IsNullOrEmpty(name) ? item.ID : name,
                State = item.State ?? "", ProtectedResource = ProtectedImageUser(item)
            });
        }
        return response;
    }

    private static IEnumerable<string> References(IEnumerable<string>? values) =>
        (values ?? []).Where(item => !string.IsNullOrWhiteSpace(item) && !item.StartsWith("<none>", StringComparison.Ordinal))
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal);
}
