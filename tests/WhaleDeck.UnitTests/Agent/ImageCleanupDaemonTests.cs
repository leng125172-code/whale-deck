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

public sealed class ImageCleanupDaemonTests
{
    [Theory]
    [InlineData("replace", 0)]
    [InlineData("busy", 1)]
    [InlineData("retagged", 1)]
    [InlineData("unconfirmed", 1)]
    [InlineData("success", 2)]
    public async Task DeleteOnlyConfirmedImages(string scenario, int attempts)
    {
        if (!OperatingSystem.IsLinux()) return;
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
            var a = "sha256:" + new string('a', 64);
            var b = "sha256:" + new string('b', 64);
            var ids = new List<string> { b, a };
            var deletes = new List<string>();
            daemon.Run(async context =>
            {
                var request = context.Request;
                var path = Uri.UnescapeDataString(request.Path.Value!);
                object response;
                if (request.Method == "GET" && path == "/images/json" &&
                    request.Query["filters"].ToString().Contains("dangling", StringComparison.Ordinal))
                    response = ids.Select(Id => new { Id, Size = 42, Containers = -1 });
                else if (request.Method == "GET" && path == "/images/json" && !request.Query.ContainsKey("filters"))
                    response = ids.Select(Id => new { Id, Size = 42, Containers = -1,
                        RepoTags = scenario == "retagged" && deletes.Count > 0 ? ["team/site:latest"] : Array.Empty<string>() });
                else if (request.Method == "GET" && path == "/containers/json" && request.Query["all"].ToString() is "1" or "true")
                    response = scenario == "busy" && deletes.Count > 0
                        ? new[] { new { ImageID = b, State = "exited" } } : Array.Empty<object>();
                else if (request.Method == "DELETE" && path.StartsWith("/images/", StringComparison.Ordinal) &&
                    request.Query["noprune"].ToString() is "1" or "true" &&
                    request.Query["force"].ToString() is "" or "0" or "false")
                {
                    var id = path[8..];
                    deletes.Add(id);
                    ids.Remove(id);
                    response = scenario == "unconfirmed" ? Array.Empty<object>() : new[] { new { Deleted = id } };
                }
                else { context.Response.StatusCode = 400; return; }
                context.Response.ContentType = "application/json";
                await context.Response.WriteAsync(JsonSerializer.Serialize(response));
            });
            await daemon.StartAsync();
            using var clientConfig = new DockerClientConfiguration(new Uri("unix://" + At("socket")));
            using var engine = new DockerEngine(null!, new OperationStore(config), new PlanStore(config), clientConfig.CreateClient());
            var options = new Dictionary<string, string> { ["images"] = "true", ["volumes"] = "false" };
            var plan = await engine.PlanAsync("", "prune", options, default);
            Assert.Equal(new[] { a, b }, plan.Changes.Skip(1));
            if (scenario == "replace") ids[0] = "sha256:" + new string('c', 64);
            Task<OperationHandle> Execute() => engine.RunActionAsync("", "prune", options, plan.PlanHash, "job", "key", default);
            var first = await Execute();
            Assert.Equal(scenario switch
            {
                "success" => "",
                "replace" => "IMAGE_CLEANUP_PLAN_REJECTED",
                _ => "IMAGE_CLEANUP_INTERRUPTED"
            }, first.ErrorCode);
            var replay = await Execute();
            Assert.Equal(first.OperationId, replay.OperationId);
            Assert.Equal(first.ResultJson, replay.ResultJson);
            Assert.Equal(scenario == "success" ? OperationState.Succeeded : OperationState.Failed, replay.State);
            Assert.Equal(new[] { a, b }.Take(attempts), deletes);
            if (scenario != "replace")
            {
                using var result = JsonDocument.Parse(replay.ResultJson);
                Assert.Equal(new[] { a, b }.Take(scenario == "unconfirmed" ? 0 : attempts),
                    result.RootElement.GetProperty("removed").EnumerateArray().Select(item => item.GetString()));
            }
        }
        finally { directory.Delete(true); }
    }
}
