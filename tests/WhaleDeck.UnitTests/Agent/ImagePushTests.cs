using System.Text.Json;
using Docker.DotNet;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using WhaleDeck.Agent.Services;
using WhaleDeck.Contracts.Agent.V1;

namespace WhaleDeck.UnitTests.Agent;

public sealed class ImagePushTests
{
    private static readonly string Id = "sha256:" + new string('a', 64);
    private static readonly string[] CoreNames = ["/alias", "/whaledeck-api"];
    private static Dictionary<string, string> Options(string target) => new() { ["target"] = target };

    [Theory]
    [InlineData("success")]
    [InlineData("stale")]
    [InlineData("changed")]
    [InlineData("missing")]
    [InlineData("protected")]
    [InlineData("core")]
    [InlineData("error")]
    [InlineData("incomplete")]
    [InlineData("no-credential")]
    [InlineData("authenticated")]
    [InlineData("wrong-repository")]
    [InlineData("symlink")]
    public async Task PushOnlyToExplicitUnchangedTag(string scenario)
    {
        if (!OperatingSystem.IsLinux()) return;
        const string repo = "127.0.0.1:5000/team/app";
        const string reference = repo + ":release";
        var digest = "sha256:" + new string('d', 64);
        var directory = Directory.CreateTempSubdirectory("wd-push-");
        try
        {
            string At(string name) => Path.Combine(directory.FullName, name);
            var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Agent:ImagePush:0:Repository"] = repo,
                ["Agent:ImagePush:1:Repository"] = "ghcr.io/team/app",
                ["Agent:ImagePush:1:Credential"] = "wd-registry-test",
                ["Agent:OperationDirectory"] = At("ops"),
                ["Agent:PlanDirectory"] = At("plans"),
                ["Agent:MaintenanceStatusPath"] = At("maintenance/status.json"),
                ["Agent:ResourceRegistryFile"] = At("registry")
            }).Build();
            var builder = WebApplication.CreateBuilder();
            builder.Logging.ClearProviders();
            builder.WebHost.ConfigureKestrel(server => server.ListenUnixSocket(At("socket")));
            await using var daemon = builder.Build();
            var planned = false;
            var external = scenario is "no-credential" or "authenticated" or "wrong-repository" or "symlink";
            var name = external ? "ghcr.io/team/app:release" : reference;
            var fixture = Guid.NewGuid().ToString("N");
            if (external && scenario != "no-credential")
            {
                var path = At("wd-registry-test");
                var repository = scenario == "wrong-repository" ? "ghcr.io/team/other" : "ghcr.io/team/app";
                await File.WriteAllTextAsync(At("fixture"), JsonSerializer.Serialize(new { repository, username = "fixture", password = fixture }));
                if (scenario == "symlink") File.CreateSymbolicLink(path, At("fixture"));
                else File.Move(At("fixture"), path);
            }
            var writes = 0;
            daemon.Run(async context =>
            {
                var request = context.Request;
                var path = Uri.UnescapeDataString(request.Path.Value!);
                object response;
                if (request.Method == "GET" && path == "/images/json")
                    response = planned && scenario == "missing" ? Array.Empty<object>() :
                        new[] { new { Id, RepoTags = new[] { planned && scenario == "protected" ? "whaledeck-api:v1" : name } } };
                else if (request.Method == "GET" && path == "/containers/json")
                    response = planned && scenario == "core"
                        ? new[] { new { Id = "core", ImageID = Id, Names = CoreNames } }
                        : Array.Empty<object>();
                else if (request.Method == "GET" && path == "/images/" + name + "/json")
                    response = new { Id = planned && scenario == "stale" ? "different" : Id };
                else if (request.Method == "POST" && path == "/images/" + (external ? "ghcr.io/team/app" : repo) + "/push" && request.Query["tag"] == "release")
                {
                    writes++;
                    if (external)
                    {
                        var encoded = request.Headers["X-Registry-Auth"].ToString().Replace('-', '+').Replace('_', '/');
                        using var auth = JsonDocument.Parse(Convert.FromBase64String(encoded.PadRight((encoded.Length + 3) / 4 * 4, '=')));
                        var data = auth.RootElement;
                        if (data.GetProperty("username").GetString() != "fixture" ||
                            data.GetProperty("serveraddress").GetString() != "ghcr.io" ||
                            data.GetProperty("password").GetString() != fixture)
                        {
                            context.Response.StatusCode = 403;
                            return;
                        }
                    }
                    context.Response.ContentType = "application/json";
                    if (scenario == "error") await context.Response.WriteAsync("{\"error\":\"private\"}\n");
                    var status = scenario == "incomplete" ? "Pushing" : $"release: digest: {digest} size: 400";
                    await context.Response.WriteAsync(JsonSerializer.Serialize(new { status }) + "\n");
                    return;
                }
                else { context.Response.StatusCode = 404; return; }
                context.Response.ContentType = "application/json";
                await context.Response.WriteAsync(JsonSerializer.Serialize(response));
            });
            await daemon.StartAsync();
            using var client = new DockerClientConfiguration(new Uri("unix://" + At("socket")));
            using var engine = new DockerEngine(new ResourceRegistry(config), new OperationStore(config), new PlanStore(config), client.CreateClient(), config, directory.FullName);
            var options = Options(name);
            var source = "image:" + Id;
            foreach (var invalid in new[] { "ghcr.io/team/unlisted:v1", "app:latest", "127.0.0.1:5000/team/app", "docker.io/team/app:v1" })
                await Assert.ThrowsAsync<InvalidOperationException>(() => engine.PlanAsync(source, "image-push", Options(invalid), default));
            var plan = await engine.PlanAsync(source, "image-push", options, default);
            Assert.Contains(name, Assert.Single(plan.Changes));
            Assert.DoesNotContain("wd-registry-test", plan.ToString());
            planned = true;
            if (scenario == "changed") options["target"] = repo + ":other";
            Task<OperationHandle> Execute() => engine.RunActionAsync(source, "image-push", options, plan.PlanHash, "job", "key", default);
            var operation = await Execute();
            var succeeds = scenario is "success" or "authenticated";
            Assert.DoesNotContain(fixture, plan.ToString());
            Assert.DoesNotContain(fixture, operation.ToString());
            Assert.Equal(succeeds ? "" : "IMAGE_PUSH_NOT_CONFIRMED", operation.ErrorCode);
            Assert.DoesNotContain("private", operation.ToString());
            if (succeeds) Assert.Contains(digest, operation.ResultJson);
            Assert.Equal(succeeds ? OperationState.Succeeded : OperationState.Failed, (await Execute()).State);
            Assert.Equal(succeeds || scenario is "error" or "incomplete" ? 1 : 0, writes);
        }
        finally { directory.Delete(true); }
    }
}
