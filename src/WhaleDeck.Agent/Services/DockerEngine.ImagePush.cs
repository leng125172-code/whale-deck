using System.Text.Json;
using System.Text.RegularExpressions;
using Docker.DotNet.Models;

namespace WhaleDeck.Agent.Services;

public sealed partial class DockerEngine
{
    private readonly string? _credentialDirectory;
    private readonly IConfiguration? _imageConfiguration;

    private sealed record PushTarget(LocalImageTag Image, string Host, string? Credential);

    private async Task<PushTarget> CheckPushAsync(string resourceId, IReadOnlyDictionary<string, string> parameters, CancellationToken token)
    {
        if (_imageConfiguration is null || parameters.Count != 1 || !parameters.TryGetValue("target", out var name) ||
            string.IsNullOrEmpty(name) || name.Length > 255)
            throw new InvalidOperationException("A configured repository and an explicit tag are required.");

        var (repo, tag) = SplitImage(name);
        var parts = repo.Split('/');
        if (parts.Length < 3 || parts[0] == "docker.io" || !parts[0].Contains('.', StringComparison.Ordinal))
            throw new InvalidOperationException("An explicit registry and namespace are required.");
        // A loopback registry is only eligible if its exact repository is configured on this Agent.
        var local = parts[0] == "127.0.0.1:5000";
        var parsed = local
            ? ParseImageTag(resourceId, new Dictionary<string, string> { ["target"] = name[(parts[0].Length + 1)..] }) with { Repo = repo }
            : ParseImageTag(resourceId, parameters);
        if (parsed.Reference != name || parsed.Tag != tag)
            throw new InvalidOperationException("Invalid registry tag.");
        var matches = _imageConfiguration.GetSection("Agent:ImagePush").GetChildren()
            .Where(section => section["Repository"] == repo).Take(2).ToArray();
        if (matches.Length != 1) throw new InvalidOperationException("Repository is not enabled for push.");
        var credential = matches[0]["Credential"];
        if (local ? credential is not null : !Regex.IsMatch(credential ?? "", @"\Awd-registry-[a-z0-9-]{1,64}\z"))
            throw new InvalidOperationException("Invalid credential configuration.");

        var source = (await ListImagesAsync(token)).SingleOrDefault(item => item.ID == parsed.Id);
        if (source is null || TagProtected(source) || source.RepoTags?.Contains(name, StringComparer.Ordinal) != true ||
            (await ListContainersAsync(true, token)).Any(item => item.ImageID == parsed.Id && ProtectedImageUser(item)) ||
            (await _client.Images.InspectImageAsync(name, token)).ID != parsed.Id)
            throw new TagSourceException();
        return new(parsed, parts[0], credential);
    }

    private async Task<AuthConfig> PushAuthAsync(PushTarget target, CancellationToken token)
    {
        if (target.Credential is null) return new AuthConfig();
        var directory = _credentialDirectory;
        if (string.IsNullOrEmpty(directory) || !Path.IsPathFullyQualified(directory))
            throw new InvalidOperationException("Registry credential unavailable.");
        var file = new FileInfo(Path.Combine(directory, target.Credential));
        if (!file.Exists || file.LinkTarget is not null || file.Length is <= 0 or > 16384)
            throw new InvalidOperationException("Registry credential unavailable.");
        using var data = JsonDocument.Parse(await File.ReadAllBytesAsync(file.FullName, token));
        var login = data.RootElement.GetProperty("username").GetString();
        var secret = data.RootElement.GetProperty("password").GetString();
        if (string.IsNullOrWhiteSpace(login) || string.IsNullOrWhiteSpace(secret) ||
            data.RootElement.GetProperty("repository").GetString() != target.Image.Repo)
            throw new InvalidOperationException("Registry credential does not match the repository.");
        return new AuthConfig { ServerAddress = target.Host, Username = login, Password = secret };
    }

    private sealed class PushProgress(string tag) : IProgress<JSONMessage>
    {
        internal string? Digest { get; private set; }
        internal bool Failed { get; private set; }

        public void Report(JSONMessage value)
        {
            Failed |= value.Error is not null || !string.IsNullOrEmpty(value.ErrorMessage);
            if (value.Status is not { } line || !line.StartsWith(tag + ": digest: ", StringComparison.Ordinal)) return;
            var match = Regex.Match(line[(tag.Length + 10)..], @"\A(sha256:[0-9a-f]{64}) size: [0-9]+\z");
            Failed |= !match.Success || Digest is not null;
            Digest = match.Groups[1].Value;
        }
    }

    private async Task<string> PushImageAsync(string resourceId, IReadOnlyDictionary<string, string> parameters, CancellationToken token)
    {
        var target = await CheckPushAsync(resourceId, parameters, token);
        var auth = await PushAuthAsync(target, token);
        var image = target.Image;
        var progress = new PushProgress(image.Tag);
        await _client.Images.PushImageAsync(image.Repo, new ImagePushParameters { Tag = image.Tag }, auth, progress, token);
        if (progress.Failed || progress.Digest is null ||
            (await _client.Images.InspectImageAsync(image.Reference, token)).ID != image.Id)
            throw new InvalidOperationException("Push was not confirmed.");
        return JsonSerializer.Serialize(new { imageId = image.Id, target = image.Reference, digest = progress.Digest });
    }
}
