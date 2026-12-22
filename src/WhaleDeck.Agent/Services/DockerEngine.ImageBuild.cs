using System.Diagnostics;
using System.Formats.Tar;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using WhaleDeck.Contracts.Agent.V1;

namespace WhaleDeck.Agent.Services;

public sealed partial class DockerEngine
{
    private const string BuildDirectory = "/etc/whaledeck/image-builds";
    private sealed record BuildInput(string Name, string Hash, string Target, byte[] Bytes);

    internal ResourceCollectionResponse BuildRecipes()
    {
        var result = new ResourceCollectionResponse();
        foreach (var entry in _imageConfiguration?.GetSection("Agent:ImageBuilds").GetChildren() ?? [])
        {
            if (!Regex.IsMatch(entry.Key, @"\A[a-z0-9][a-z0-9-]{0,47}\z") ||
                !Regex.IsMatch(entry.Value ?? "", @"\A[a-f0-9]{64}\z")) continue;
            result.Resources.Add(new ResourceSnapshot
            {
                ResourceId = $"build:{entry.Key}:{entry.Value}", DisplayName = entry.Key,
                Version = entry.Value, ResourceType = "ImageBuild", State = "Configured"
            });
        }
        return result;
    }

    private async Task<BuildInput> CheckBuildAsync(string resourceId, IReadOnlyDictionary<string, string> parameters, CancellationToken token)
    {
        var recipe = BuildRecipes().Resources.SingleOrDefault(item => item.ResourceId == resourceId);
        if (recipe is null || parameters.Count != 1 || !parameters.TryGetValue("target", out var target) ||
            string.IsNullOrWhiteSpace(target) || target.Length > 255)
            throw new InvalidOperationException("Unknown build or invalid tag.");
        _ = ParseTargetTag("", target);
        await RequireUnusedTagAsync(target, token);
        var file = new FileInfo(Path.Combine(BuildDirectory, recipe.DisplayName + ".tar"));
        if (file.Directory?.LinkTarget is not null || file.LinkTarget is not null || !file.Exists ||
            file.Length is <= 0 or > 134217728)
            throw new InvalidOperationException("Build archive unavailable.");
        // Send precisely the bytes verified here, even if the administrator replaces the file later.
        var bytes = new byte[checked((int)file.Length)];
        await using var stream = file.OpenRead();
        await stream.ReadExactlyAsync(bytes, token);
        if (stream.ReadByte() != -1 || Convert.ToHexStringLower(SHA256.HashData(bytes)) != recipe.Version)
            throw new InvalidOperationException("Build archive changed.");
        ValidateBuildContext(bytes);
        return new(recipe.DisplayName, recipe.Version, target, bytes);
    }

    internal static void ValidateBuildContext(byte[] bytes)
    {
        using var archive = new TarReader(new MemoryStream(bytes, writable: false));
        var names = new HashSet<string>(StringComparer.Ordinal);
        var found = false;
        while (archive.GetNextEntry() is { } entry)
        {
            var name = entry.Name.StartsWith("./", StringComparison.Ordinal) ? entry.Name[2..] : entry.Name;
            if (entry.EntryType == TarEntryType.Directory && name is "" or ".") continue;
            if (entry.EntryType == TarEntryType.Directory) name = name.TrimEnd('/');
            if (entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile or TarEntryType.Directory) ||
                name.Length > 1024 || name.Contains('\\') || name.Any(char.IsControl) ||
                name.Split('/').Any(part => part is "" or "." or ".." or ".git" or ".env") ||
                !names.Add(name) || names.Count > 10000)
                throw new InvalidDataException("Invalid build member.");
            if (name != "Dockerfile") continue;
            if (entry.Length is <= 0 or > 65536 || entry.DataStream is null)
                throw new InvalidDataException("Invalid Dockerfile.");
            using var reader = new StreamReader(entry.DataStream, new UTF8Encoding(false, true), false, leaveOpen: true);
            var text = reader.ReadToEnd();
            var stages = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var raw in text.Split('\n'))
            {
                var line = raw.Trim();
                if (line.Length == 0) continue;
                if (line.StartsWith('#'))
                {
                    if (line.Contains('=')) throw new InvalidDataException("Dockerfile directives are disabled.");
                    continue;
                }
                var words = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                if (words[0].Equals("FROM", StringComparison.OrdinalIgnoreCase))
                {
                    if (words.Length is not (2 or 4) || words[1] != "scratch" && !stages.Contains(words[1]) &&
                        !Regex.IsMatch(words[1], @"\A[a-z0-9._/-]+@sha256:[0-9a-f]{64}\z"))
                        throw new InvalidDataException("Pin the base image by digest.");
                    if (words.Length == 4 && (!words[2].Equals("AS", StringComparison.OrdinalIgnoreCase) || !stages.Add(words[3])))
                        throw new InvalidDataException("Invalid build stage.");
                    found = true;
                }
                if (words[0].Equals("ADD", StringComparison.OrdinalIgnoreCase) ||
                    line.Contains("--network", StringComparison.OrdinalIgnoreCase) ||
                    line.Contains("--mount", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Unsupported build instruction.");
                foreach (var word in words.Where(word => word.StartsWith("--from=", StringComparison.OrdinalIgnoreCase)))
                    if (!stages.Contains(word[7..])) throw new InvalidDataException("Unknown build stage.");
            }
        }
        if (!found) throw new InvalidDataException("Missing Dockerfile or base image.");
    }

    internal sealed class BuildFailure(string code, string? step = null) : Exception(code)
    {
        internal string? Step { get; } = step;
    }

    private async Task<string?> ExecuteBuildAsync(string resourceId, IReadOnlyDictionary<string, string> parameters,
        string? planHash, OperationHandle operation, CancellationToken token)
    {
        await _imageWrites.WaitAsync(token);
        try
        {
            _plans.VerifyAndConsume(planHash ?? "", resourceId, "image-build", NormalizePlanParameters(parameters));
            return await BuildImageAsync(resourceId, parameters, operation, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (BuildFailure) { throw; }
        catch (Exception error)
        {
            // Never pass raw Docker, archive or process messages to the operation log.
            throw new BuildFailure(error switch
            {
                TagInUseException => "IMAGE_TAG_IN_USE",
                OperationCanceledException => "IMAGE_BUILD_INTERRUPTED",
                _ when operation.Phase == "Building" || operation.Phase.StartsWith("BuildStep:", StringComparison.Ordinal) => "IMAGE_BUILD_FAILED",
                _ when operation.Phase == "VerifyingImage" => "IMAGE_BUILD_NOT_CONFIRMED",
                _ => "IMAGE_BUILD_PLAN_REJECTED"
            });
        }
        finally { _imageWrites.Release(); }
    }

    private async Task<string> BuildImageAsync(string resourceId, IReadOnlyDictionary<string, string> parameters,
        OperationHandle operation, CancellationToken token)
    {
        var input = await CheckBuildAsync(resourceId, parameters, token);
        operation.Phase = "Building";
        operation.ProgressPercent = 30;
        _operations.Save(operation);
        var lastUpdate = Stopwatch.StartNew();
        var id = await RunBuildxAsync(input.Bytes, phase =>
        {
            if (operation.Phase == phase || operation.Phase != "Building" && lastUpdate.Elapsed < TimeSpan.FromSeconds(2)) return;
            operation.Phase = phase;
            _operations.Save(operation);
            lastUpdate.Restart();
        }, token);
        operation.Phase = "VerifyingImage";
        operation.ProgressPercent = 90;
        _operations.Save(operation);
        await AddImageTagAsync("image:" + id, parameters, token);
        return JsonSerializer.Serialize(new { imageId = id, target = input.Target, contextSha256 = input.Hash });
    }

    private static async Task<string> RunBuildxAsync(byte[] bytes, Action<string> report, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromMinutes(15));
        var folder = Directory.CreateTempSubdirectory("wd-build-");
        try
        {
            var output = Path.Combine(folder.FullName, "image-id");
            var start = new ProcessStartInfo("/usr/bin/docker")
            {
                UseShellExecute = false, WorkingDirectory = folder.FullName,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
            };
            start.Environment.Clear();
            start.Environment["HOME"] = folder.FullName;
            start.Environment["PATH"] = "/usr/bin:/bin";
            foreach (var arg in new[] { "buildx", "build", "--network=none", "--load", "--provenance=false",
                         "--progress=rawjson", "--iidfile", output, "-" }) start.ArgumentList.Add(arg);
            using var process = Process.Start(start) ?? throw new InvalidOperationException("Build unavailable.");
            var stdout = process.StandardOutput.BaseStream.CopyToAsync(Stream.Null, timeout.Token);
            var stderr = ImageBuildProgress.ReadAsync(process.StandardError.BaseStream, report, timeout.Token);
            try
            {
                try { await process.StandardInput.BaseStream.WriteAsync(bytes, timeout.Token); }
                finally { process.StandardInput.Close(); }
                await process.WaitForExitAsync(timeout.Token);
                var failedStep = await stderr;
                if (process.ExitCode != 0) throw new BuildFailure("IMAGE_BUILD_FAILED", failedStep);
                if (new FileInfo(output).Length > 80) throw new InvalidOperationException("Build failed.");
                var id = (await File.ReadAllTextAsync(output, token)).Trim();
                if (!Regex.IsMatch(id, @"\Asha256:[0-9a-f]{64}\z")) throw new InvalidDataException("No image ID.");
                return id;
            }
            finally
            {
                if (!process.HasExited) process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync(CancellationToken.None);
                await Task.WhenAll(stdout, stderr);
            }
        }
        finally { folder.Delete(recursive: true); }
    }
}
