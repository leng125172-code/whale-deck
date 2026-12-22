using System.Net;
using System.Text.Json;
using Docker.DotNet.Models;
using WhaleDeck.Agent.Services;
using WhaleDeck.Contracts.Agent.V1;

namespace WhaleDeck.UnitTests.Agent;

public sealed class ImageUpdateTests
{
    private static readonly string Id = "sha256:" + new string('a', 64);
    private static readonly string Local = "sha256:" + new string('b', 64);

    private sealed class Registry(string remote) : HttpMessageHandler
    {
        public int Count { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Count++;
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal("http://localhost/distribution/postgres:17/json", request.RequestUri!.AbsoluteUri);
            return Task.FromResult(new HttpResponseMessage(remote == "denied" ? HttpStatusCode.Unauthorized : HttpStatusCode.OK)
            {
                Content = new StringContent(remote == "invalid" ? "{" : JsonSerializer.Serialize(new { Descriptor = new { digest = remote } }))
            });
        }
    }

    [Theory]
    [InlineData("same", "Current", 1)]
    [InlineData("different", "Changed", 1)]
    [InlineData("retagged", "LocalChanged", 1)]
    [InlineData("untagged", "LocalChanged", 0)]
    [InlineData("unrelated", "NoBaseline", 0)]
    [InlineData("denied", "Unavailable", 1)]
    [InlineData("invalid", "Unavailable", 1)]
    [InlineData("bad-digest", "Unavailable", 1)]
    [InlineData("unapproved", "Unsupported", 0)]
    public async Task ComparesRepositoryDigestsOnly(string scenario, string expected, int calls)
    {
        var handler = new Registry(scenario switch
        {
            "same" => Local, "different" or "retagged" => Id, _ => scenario
        });
        using var client = new HttpClient(handler);
        var tag = scenario == "unapproved" ? "unknown.invalid/postgres:17" : "postgres:17";
        var request = new ImageUpdateRequest { ResourceId = "image:" + Id, Reference = tag };
        var reads = 0;
        Task<ImageInspectResponse> Read(string reference, bool pullIfMissing, CancellationToken token)
        {
            Assert.False(pullIfMissing);
            Assert.Equal(tag, reference);
            reads++;
            return Task.FromResult(new ImageInspectResponse
            {
                ID = scenario == "retagged" && reads > 1 ? Local : Id,
                RepoTags = scenario == "untagged" ? [] : [tag],
                RepoDigests = scenario == "unrelated" ? ["ghcr.io/postgres@" + Local] :
                    ["other@" + Id, "docker.io/library/postgres@" + Local, "postgres@" + Local]
            });
        }
        var result = await ImageUpdateCheck.ReadAsync(request, Read, client, default);
        Assert.Equal(expected, result.Status);
        Assert.Equal(calls, handler.Count);
        if (expected is "Current" or "Changed") Assert.Equal(Local, Assert.Single(result.LocalDigests));
        else Assert.Empty(result.RemoteDigest);
    }

    [Fact]
    public async Task CompareInstalledPublicPostgresTagWhenEnabled()
    {
        if (Environment.GetEnvironmentVariable("WHALEDECK_TEST_PUBLIC_POSTGRES_TAG") != "1") return;
        using var docker = new DockerEngine(null!, null!, null!);
        using var client = DockerStorageUsage.CreateDaemonClient(128 * 1024);
        var image = await docker.InspectImageAsync("postgres:17", false, default);
        var result = await ImageUpdateCheck.ReadAsync(new ImageUpdateRequest
        {
            ResourceId = "image:" + image.ID, Reference = "postgres:17"
        }, docker.InspectImageAsync, client, default);
        Assert.True(result.Status is "Current" or "Changed", result.Status);
        Assert.Matches("^sha256:[a-f0-9]{64}$", result.RemoteDigest);
        Assert.Equal(result.LocalDigests.Contains(result.RemoteDigest) ? "Current" : "Changed", result.Status);
        Assert.Equal(image.ID, (await docker.InspectImageAsync("postgres:17", false, default)).ID);
    }
}
