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

public sealed class ImagePullDaemonTests
{
    [Theory]
    [InlineData("extra")]
    [InlineData("whitespace")]
    [InlineData("error")]
    [InlineData("detail")]
    [InlineData("empty")]
    [InlineData("missing")]
    [InlineData("invalid")]
    [InlineData("success")]
    [InlineData("digest")]
    public async Task PullRequiresBothSuccessfulStreamAndLocalImage(string scenario)
    {
        if (!OperatingSystem.IsLinux()) return;
        var pinned = scenario == "digest";
        var success = scenario == "success" || pinned;
        var reference = pinned ? "ghcr.io/team/app@sha256:" + new string('b', 64) : "postgres:17";
        var directory = Directory.CreateTempSubdirectory("wd-images-");
        try
        {
            string At(string name) => Path.Combine(directory.FullName, name);
            var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Agent:OperationDirectory"] = At("ops"),
                ["Agent:PlanDirectory"] = At("plans"),
                ["Agent:MaintenanceStatusPath"] = At("maintenance/status.json")
            }).Build();
            var builder = WebApplication.CreateBuilder();
            builder.Logging.ClearProviders();
            builder.WebHost.ConfigureKestrel(server => server.ListenUnixSocket(At("socket")));
            await using var daemon = builder.Build();
            var requests = 0;
            var pulls = 0;
            var inspections = 0;
            daemon.Run(async context =>
            {
                requests++;
                var request = context.Request;
                context.Response.ContentType = "application/json";
                if (request.Method == "POST" && request.Path == "/images/create" &&
                    request.Query["fromImage"] == (pinned ? reference : "postgres") &&
                    request.Query["tag"].ToString() == (pinned ? "" : "17"))
                {
                    pulls++;
                    if (scenario == "empty") return;
                    await context.Response.WriteAsync("{\"status\":\"Pulling\"}\n");
                    if (scenario == "error") await context.Response.WriteAsync("{\"error\":\"private\"}\n");
                    if (scenario == "detail") await context.Response.WriteAsync("{\"errorDetail\":{\"message\":\"private\"}}\n");
                    await context.Response.WriteAsync("{\"status\":\"Done\"}\n");
                    return;
                }
                if (request.Method == "GET" && Uri.UnescapeDataString(request.Path.ToString()) == $"/images/{reference}/json")
                {
                    inspections++;
                    if (scenario != "missing")
                    {
                        var id = scenario == "invalid" ? "bad" : "sha256:" + new string('a', 64);
                        await context.Response.WriteAsync(JsonSerializer.Serialize(new { Id = id }));
                        return;
                    }
                }
                context.Response.StatusCode = 404;
            });
            await daemon.StartAsync();
            using var clientConfig = new DockerClientConfiguration(new Uri("unix://" + At("socket")));
            using var engine = new DockerEngine(null!, new OperationStore(config), new PlanStore(config), clientConfig.CreateClient());
            var options = new Dictionary<string, string> { ["image"] = reference };
            if (scenario == "extra") options["target"] = "private";
            if (scenario == "whitespace") options["image"] = " postgres:17";
            Task<OperationHandle> Execute() => engine.RunActionAsync("", "pull", options, null, "job", "key", default);
            var first = await Execute();
            var replay = await Execute();
            Assert.Equal(first.OperationId, replay.OperationId);
            var rejected = scenario is "extra" or "whitespace";
            if (rejected) Assert.Equal(0, requests);
            Assert.Equal(rejected ? 0 : 1, pulls);
            Assert.Equal(scenario is "missing" or "invalid" or "success" or "digest" ? 1 : 0, inspections);
            Assert.Equal(success ? OperationState.Succeeded : OperationState.Failed, first.State);
            Assert.Equal(success ? "" : "IMAGE_PULL_NOT_CONFIRMED", first.ErrorCode);
            Assert.Equal(first.ResultJson, replay.ResultJson);
            Assert.Equal(success
                ? JsonSerializer.Serialize(new { imageId = "sha256:" + new string('a', 64), target = reference })
                : "", first.ResultJson);
            Assert.DoesNotContain("private", first.ToString());
        }
        finally { directory.Delete(true); }
    }
}
