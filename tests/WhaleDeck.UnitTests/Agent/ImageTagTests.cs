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

public sealed class ImageTagTests
{
    private static readonly string Id = "sha256:" + new string('a', 64);
    private static readonly string[] CoreNames = ["/alias", "/whaledeck-api"];
    private static Dictionary<string, string> Options(string target) => new() { ["target"] = target };

    [Theory]
    [InlineData("demo")]
    [InlineData("demo:")]
    [InlineData("demo:-bad")]
    [InlineData("demo:bad\n")]
    [InlineData("Demo/repo:latest")]
    [InlineData("localhost:5000/demo:v1")]
    [InlineData("repo@sha256:abcd")]
    [InlineData("whaledeck-release/api:v1")]
    [InlineData("docker.io/database-platform/db:old")]
    [InlineData("not-approved.invalid/testing:v2")]
    [InlineData("a//b:v1")]
    public void RejectsAmbiguousOrReservedTargets(string name)
    {
        Assert.Throws<InvalidOperationException>(() => DockerEngine.ParseImageTag("image:" + Id, Options(name)));
    }

    [Fact]
    public void RequiresExactSourceAndOptions()
    {
        var args = Options("ghcr.io/team/app:Release-1.2");
        Assert.Equal(args["target"], DockerEngine.ParseImageTag("image:" + Id, args).Reference);
        Assert.Throws<InvalidOperationException>(() => DockerEngine.ParseImageTag("image:demo:old", args));
        args["force"] = "true";
        Assert.Throws<InvalidOperationException>(() => DockerEngine.ParseImageTag("image:" + Id, args));
    }

    [Theory]
    [InlineData("success")]
    [InlineData("conflict")]
    [InlineData("missing")]
    [InlineData("protected")]
    [InlineData("core")]
    [InlineData("mismatch")]
    [InlineData("changed")]
    public async Task RevalidatesBeforeTaggingAndChecksTheResult(string scenario)
    {
        if (!OperatingSystem.IsLinux()) return;
        var directory = Directory.CreateTempSubdirectory("wd-tags-");
        try
        {
            string At(string name) => Path.Combine(directory.FullName, name);
            var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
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
            var writes = 0;
            daemon.Run(async context =>
            {
                var request = context.Request;
                var path = Uri.UnescapeDataString(request.Path.Value!);
                object response;
                if (request.Method == "GET" && path == "/images/json")
                    response = planned && scenario == "missing" ? Array.Empty<object>() :
                        new[] { new { Id, RepoTags = new[] { planned && scenario == "protected" ? "whaledeck-api:v1" : "app:old" } } };
                else if (request.Method == "GET" && path == "/containers/json")
                    response = planned && scenario == "core"
                        ? new[] { new { Id = "core", ImageID = Id, Names = CoreNames } }
                        : Array.Empty<object>();
                else if (request.Method == "GET" && path == "/images/app:release/json")
                {
                    if (writes == 0 && !(planned && scenario == "conflict"))
                    {
                        context.Response.StatusCode = 404;
                        response = new { message = "No such image" };
                    }
                    else response = new { Id = scenario == "mismatch" ? "sha256:" + new string('b', 64) : Id };
                }
                else if (request.Method == "POST" && path == $"/images/{Id}/tag" &&
                         request.Query["repo"] == "app" && request.Query["tag"] == "release")
                {
                    writes++;
                    context.Response.StatusCode = 201;
                    return;
                }
                else { context.Response.StatusCode = 400; return; }
                context.Response.ContentType = "application/json";
                await context.Response.WriteAsync(JsonSerializer.Serialize(response));
            });
            await daemon.StartAsync();
            using var client = new DockerClientConfiguration(new Uri("unix://" + At("socket")));
            using var engine = new DockerEngine(new ResourceRegistry(config), new OperationStore(config), new PlanStore(config), client.CreateClient());
            var options = Options("app:release");
            var source = "image:" + Id;
            var plan = await engine.PlanAsync(source, "image-tag", options, default);
            Assert.Contains("app:release", Assert.Single(plan.Changes));
            planned = true;
            if (scenario == "changed") options["target"] = "app:other";
            Task<OperationHandle> Execute() => engine.RunActionAsync(source, "image-tag", options, plan.PlanHash, "job", "key", default);
            var operation = await Execute();
            Assert.Equal(scenario switch
            {
                "success" => "",
                "conflict" => "IMAGE_TAG_IN_USE",
                "missing" or "protected" or "core" => "IMAGE_TAG_SOURCE_UNAVAILABLE",
                _ => "IMAGE_TAG_NOT_CONFIRMED"
            }, operation.ErrorCode);
            if (scenario == "success") Assert.Contains(Id, operation.ResultJson);
            Assert.Equal(scenario == "success" ? OperationState.Succeeded : OperationState.Failed, (await Execute()).State);
            Assert.Equal(scenario is "success" or "mismatch" ? 1 : 0, writes);
        }
        finally { directory.Delete(true); }
    }
}
