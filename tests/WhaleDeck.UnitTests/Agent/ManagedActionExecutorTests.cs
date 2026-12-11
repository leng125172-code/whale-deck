using System.Reflection;
using WhaleDeck.Agent.Services;

namespace WhaleDeck.UnitTests.Agent;

public sealed class ManagedActionExecutorTests
{
    [Theory]
    [InlineData("alpine:3.22")]
    [InlineData("library/alpine:3.22")]
    [InlineData("ghcr.io/example/service:1.2.3")]
    [InlineData("docker.xuanyuan.run/r/library/nginx:latest")]
    public void ImageValidationAcceptsTagsAndApprovedRegistries(string image) => InvokeValidateImage(image);

    [Theory]
    [InlineData("unapproved.example/service:1.0")]
    [InlineData("localhost/service:1.0")]
    [InlineData("../service:1.0")]
    public void ImageValidationRejectsUnapprovedOrUnsafeReferences(string image)
    {
        var exception = Assert.Throws<TargetInvocationException>(() => InvokeValidateImage(image));
        Assert.IsType<InvalidOperationException>(exception.InnerException);
    }

    [Theory]
    [InlineData("chore: save workstation configuration")]
    [InlineData("文档：保存工作站配置")]
    public void CommitMessageValidationAcceptsBoundedText(string message) => InvokePrivate("ValidateCommitMessage", message);

    [Theory]
    [InlineData("no")]
    [InlineData("line one\nline two")]
    [InlineData("contains\0control")]
    public void CommitMessageValidationRejectsShortOrControlText(string message)
    {
        var exception = Assert.Throws<TargetInvocationException>(() => InvokePrivate("ValidateCommitMessage", message));
        Assert.IsType<InvalidOperationException>(exception.InnerException);
    }

    [Theory]
    [InlineData(".env", true)]
    [InlineData("authentik/.env.production", true)]
    [InlineData("certificates/server.key", true)]
    [InlineData("settings/client-secret.json", true)]
    [InlineData(".env.example", false)]
    [InlineData("validation/check-whaledeck-credentials.sh", false)]
    public void RepositoryFileValidationDistinguishesSecretsFromTemplatesAndTools(string path, bool expected)
    {
        var method = typeof(ManagedActionExecutor).GetMethod("IsSensitiveRepositoryFile", BindingFlags.NonPublic | BindingFlags.Static)
            ?? throw new InvalidOperationException("IsSensitiveRepositoryFile was not found.");
        Assert.Equal(expected, method.Invoke(null, [path]));
    }

    [Theory]
    [InlineData("compose.yml", true)]
    [InlineData("settings.json", true)]
    [InlineData("service.toml", true)]
    [InlineData("scripts/backup.sh", false)]
    [InlineData("docs/README.md", false)]
    public void RepositoryContentInspectionTargetsConfigurationFormats(string path, bool expected)
    {
        var method = typeof(ManagedActionExecutor).GetMethod("ShouldInspectRepositoryContent", BindingFlags.NonPublic | BindingFlags.Static)
            ?? throw new InvalidOperationException("ShouldInspectRepositoryContent was not found.");
        Assert.Equal(expected, method.Invoke(null, [path]));
    }

    [Theory]
    [InlineData("1.4.2", "*", true)]
    [InlineData("1.4.2", "1.4.*", true)]
    [InlineData("1.4.2", ">=1.3.0", true)]
    [InlineData("1.4.2", "1.4.2", true)]
    [InlineData("1.4.2", "2.*", false)]
    [InlineData("latest", ">=1.0.0", false)]
    public void VersionPolicyIsDeterministic(string version, string policy, bool expected)
    {
        var method = typeof(ManagedActionExecutor).GetMethod("VersionMatchesPolicy", BindingFlags.NonPublic | BindingFlags.Static)
            ?? throw new InvalidOperationException("VersionMatchesPolicy was not found.");
        Assert.Equal(expected, method.Invoke(null, [version, policy]));
    }

    [Fact]
    public void MaintenanceWindowUsesConfiguredShanghaiTime()
    {
        var method = typeof(ManagedActionExecutor).GetMethod("IsInMaintenanceWindow", BindingFlags.NonPublic | BindingFlags.Static)
            ?? throw new InvalidOperationException("IsInMaintenanceWindow was not found.");
        var sunday2030 = new DateTimeOffset(2026, 10, 11, 12, 30, 0, TimeSpan.Zero);
        Assert.Equal(true, method.Invoke(null, ["Sun@20:00-23:59", sunday2030]));
        Assert.Equal(false, method.Invoke(null, ["Mon@20:00-23:59", sunday2030]));
    }

    [Theory]
    [InlineData("/data/GitRepos/database-platform")]
    [InlineData("/srv/whaledeck/repos/database-platform")]
    public void ConfigurationRepositoryUsesTheRegisteredNormalizedPath(string path)
    {
        var resource = new RegisteredResource("database-platform.repository", "GitRepository", "database-platform", "CriticalData", path);
        var method = typeof(ManagedActionExecutor).GetMethod("RegisteredRepositoryPath", BindingFlags.NonPublic | BindingFlags.Static)
            ?? throw new InvalidOperationException("RegisteredRepositoryPath was not found.");
        Assert.Equal(path, method.Invoke(null, [resource]));
    }

    [Fact]
    public async Task ConfigurationRepositoryRejectsWrongResourceAndUnsafePathsBeforeAnyProcess()
    {
        var executor = new ManagedActionExecutor(null!, null!);
        var valid = new RegisteredResource("database-platform.repository", "GitRepository", "database-platform", "CriticalData", "/srv/repos/database-platform");
        RegisteredResource[] rejected = [valid with { Id = "another-resource" }, valid with { Type = "ManagedDirectory" },
            valid with { Path = null }, valid with { Path = "relative/database-platform" }, valid with { Path = "/srv/../database-platform" },
            valid with { Path = "/srv//database-platform" }, valid with { Path = "/srv/database-platform/" },
            valid with { Path = "/srv/other" }, valid with { Path = "/srv/$HOME/database-platform" },
            valid with { Path = "/srv/a b/database-platform" }, valid with { Path = "/srv/a\0/database-platform" }];
        foreach (var resource in rejected)
            await Assert.ThrowsAsync<InvalidOperationException>(() => executor.ExecuteAsync("ConfigRepository", resource, "snapshot", new Dictionary<string, string>(), CancellationToken.None));
    }

    private static void InvokeValidateImage(string image)
        => InvokePrivate("ValidateImage", image);

    private static void InvokePrivate(string methodName, string value)
    {
        var method = typeof(ManagedActionExecutor).GetMethod(methodName, BindingFlags.NonPublic | BindingFlags.Static)
            ?? throw new InvalidOperationException($"{methodName} was not found.");
        method.Invoke(null, [value]);
    }
}
