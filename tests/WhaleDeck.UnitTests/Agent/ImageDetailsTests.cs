using Docker.DotNet;
using Grpc.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using WhaleDeck.Agent.Services;

namespace WhaleDeck.UnitTests.Agent;

public sealed class ImageDetailsTests
{
    private static readonly string[] Demo = ["/demo"];
    private static readonly string[] Core = ["/alias", "/whaledeck-api"];
    private static readonly string[] Other = ["/another"];
    private static readonly string[] FixtureEnv = ["PRIVATE=hidden"];

    [Theory]
    [InlineData("complete", StatusCode.OK)]
    [InlineData("missing", StatusCode.NotFound)]
    [InlineData("changed", StatusCode.FailedPrecondition)]
    [InlineData("tag", StatusCode.InvalidArgument)]
    public async Task ReadsOnlyRequestedLocalImageAndExactContainerUsers(string scenario, StatusCode expected)
    {
        if (!OperatingSystem.IsLinux()) return;
        var directory = Directory.CreateTempSubdirectory("wd-image-details-");
        try
        {
            string At(string name) => Path.Combine(directory.FullName, name);
            var builder = WebApplication.CreateBuilder();
            builder.Logging.ClearProviders();
            builder.WebHost.ConfigureKestrel(server => server.ListenUnixSocket(At("socket")));
            var config = builder.Configuration;
            config["Agent:OperationDirectory"] = At("ops");
            config["Agent:PlanDirectory"] = At("plans");
            config["Agent:MaintenanceStatusPath"] = At("maintenance/status.json");
            config["Agent:ResourceRegistryFile"] = At("registry");
            await using var daemon = builder.Build();
            var id = "sha256:" + new string('a', 64);
            var other = "sha256:" + new string('b', 64);
            var tags = Enumerable.Range(1, 26).Select(i => $"team/app:v{i}").ToArray();
            var digests = Enumerable.Range(1, 22).Select(i => $"team/app{i}@{other}").ToArray();
            var calls = 0;
            daemon.Run(async context =>
            {
                calls++;
                var request = context.Request;
                var path = Uri.UnescapeDataString(request.Path.Value!);
                if (request.Method != "GET") context.Response.StatusCode = 405;
                else if (path == "/images/" + id + "/json" && scenario != "missing")
                    await context.Response.WriteAsJsonAsync(new
                    {
                        Id = scenario == "changed" ? other : id, Os = "linux", Architecture = "arm64",
                        RepoTags = tags.Append("<none>:<none>").Append(tags[0]), RepoDigests = digests,
                        Config = new { Env = FixtureEnv }
                    });
                else if (path == "/containers/json" && request.Query["all"] == "1")
                    await context.Response.WriteAsJsonAsync(new[]
                    {
                        new { Id = "web", ImageID = id, Names = Demo, State = "exited" },
                        new { Id = "core", ImageID = id, Names = Core, State = "running" },
                        new { Id = "other", ImageID = other, Names = Other, State = "running" }
                    });
                else context.Response.StatusCode = 404;
            });
            await daemon.StartAsync();
            using var client = new DockerClientConfiguration(new Uri("unix://" + At("socket")));
            using var engine = new DockerEngine(new ResourceRegistry(config), new OperationStore(config), new PlanStore(config), client.CreateClient());
            if (expected != StatusCode.OK)
            {
                var error = await Assert.ThrowsAsync<RpcException>(() =>
                    engine.ReadLocalImageAsync("image:" + (scenario == "tag" ? tags[0] : id), default));
                Assert.Equal(expected, error.StatusCode);
                Assert.Equal(scenario == "tag" ? 0 : 1, calls);
                return;
            }
            var result = await engine.ReadLocalImageAsync("image:" + id, default);
            Assert.Equal(2, calls);
            Assert.Equal(tags.Order(StringComparer.Ordinal), result.Tags);
            Assert.Equal(digests.Order(StringComparer.Ordinal), result.RepoDigests);
            Assert.Equal("arm64", result.Architecture);
            Assert.DoesNotContain("hidden", result.ToString());
            Assert.Collection(result.Containers,
                item => Assert.True(item.ProtectedResource),
                item => { Assert.Equal("demo", item.Name); Assert.Equal("exited", item.State); });
        }
        finally { directory.Delete(true); }
    }
}
