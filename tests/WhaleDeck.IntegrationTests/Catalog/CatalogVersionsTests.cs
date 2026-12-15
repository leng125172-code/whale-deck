using System.Net;
using System.Reflection;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using WhaleDeck.Api.Controllers;
using WhaleDeck.Application.Abstractions;
using WhaleDeck.Application.Models;
using WhaleDeck.Contracts.Applications;
using WhaleDeck.Infrastructure.Catalog;

namespace WhaleDeck.IntegrationTests.Catalog;

public sealed class CatalogVersionsTests
{
    private static readonly CatalogApplicationDto Nginx =
        new("library-nginx", "nginx", "", "library/nginx", "latest", null, false, null);

    [Fact]
    public void CatalogVersionReadIsAdministratorOnlyAndDoesNotCacheLocalInventory()
    {
        var method = typeof(ManagementController).GetMethod(nameof(ManagementController.CatalogTags))!;
        Assert.Equal("Administrator", typeof(ManagementController).GetCustomAttribute<AuthorizeAttribute>()?.Policy);
        Assert.Null(method.GetCustomAttribute<AllowAnonymousAttribute>());
        Assert.True(method.GetCustomAttribute<ResponseCacheAttribute>()?.NoStore);
        Assert.Equal("applications/catalog-tags", method.GetCustomAttribute<HttpGetAttribute>()?.Template);
    }

    [Fact]
    public async Task LocalTagsMatchExactDockerHubAliasesAndNeverContactTheHub()
    {
        var (versions, agent, hub) = Create();
        agent.Resources = [Image("nginx:alpine,library/nginx:1.2,docker.io/library/nginx:1.2,nginx:UPPER,nginx:bad..tag"),
            Image("example.invalid/library/nginx:private,other/nginx:latest,nginx:not/listed,nginx:bad@tag")];
        var result = await versions.ListAsync(Nginx.Id, Nginx.Image, "local", 1, null, default);
        Assert.Equal(["1.2", "UPPER", "alpine"], result!.Tags);
        Assert.False(result.HasMore);
        Assert.Equal(1, agent.ResourceReads);
        Assert.Equal(0, agent.Inspections);
        Assert.Empty(hub.Requests);
    }

    [Fact]
    public async Task LocalPagesIncludeSearchAndShortOfficialNames()
    {
        var (versions, agent, hub) = Create(Nginx with { Image = "nginx", Source = "builtin" });
        agent.Resources = Enumerable.Range(1, 21).Select(n => Image($"library/nginx:v{n:D2}")).ToArray();
        var first = await versions.ListAsync(Nginx.Id, "nginx", "local", 1, "V", default);
        Assert.True(first!.HasMore);
        Assert.Equal(20, first.Tags.Count);
        var second = await versions.ListAsync(Nginx.Id, "nginx", "local", 2, "V", default);
        Assert.Equal(["v21"], second!.Tags);
        Assert.False(second.HasMore);
        Assert.Empty(hub.Requests);
    }

    [Theory]
    [InlineData("hub", 0, null)]
    [InlineData("hub", 10001, null)]
    [InlineData("hub", 1, "tag&other")]
    [InlineData("hub", 1, "tag/other")]
    [InlineData("external", 1, "v1")]
    public async Task InvalidQueryDoesNotStartLookup(string source, int page, string? filter)
    {
        var (versions, agent, hub) = Create();
        var result = await versions.ListAsync(Nginx.Id, Nginx.Image, source, page, filter, default);
        Assert.Equal("invalid", result!.Status);
        Assert.Empty(hub.Requests);
        Assert.Equal(0, agent.ResourceReads);
    }

    [Fact]
    public async Task ChangedRankingAndFixedTemplatesCannotTriggerDownloads()
    {
        var (versions, agent, hub) = Create();
        Assert.Null(await versions.ListAsync(Nginx.Id, "library/redis", "hub", 1, "", default));
        Assert.Null(await versions.ListAsync("old", Nginx.Image, "local", 1, "", default));
        Assert.Equal("invalid", (await versions.ListAsync(Nginx.Id, "../nginx", "hub", 1, "", default))!.Status);
        var id = BundledApplications.Purchase.Id;
        var (collision, _, client) = Create(Nginx with { Id = id });
        Assert.Null(await collision.ListAsync(id, Nginx.Image, "hub", 1, "", default));
        Assert.Empty(client.Requests);
        Assert.Empty(hub.Requests);
        Assert.Equal(0, agent.ResourceReads);
    }

    [Fact]
    public async Task HubPagesOnlyReturnActiveLinuxAmd64TagsForTheChosenRepository()
    {
        var (versions, agent, hub) = Create();
        hub.Body = JsonSerializer.Serialize(new
        {
            next = "https://example.invalid/never",
            results = new[] { Row("1.3"), Row("1.3"), Row("1.4", "arm64"), Row("1.5", os: "windows"),
                Row("1.6", status: "inactive"), Row("1.bad/tag"), Row("1.7", imageStatus: "inactive"), Row("2.0") }
        });
        var result = await versions.ListAsync(Nginx.Id, Nginx.Image, "hub", 2, "1.", default);
        Assert.Equal("ok", result!.Status);
        Assert.Equal(["1.3"], result.Tags);
        Assert.True(result.HasMore);
        Assert.Equal("https://hub.docker.com/v2/namespaces/library/repositories/nginx/tags?page_size=20&page=2&name=1.",
            Assert.Single(hub.Requests));
        Assert.Equal(0, agent.ResourceReads);
    }

    [Theory]
    [InlineData(429, "limited")]
    [InlineData(404, "not-found")]
    [InlineData(302, "unavailable")]
    [InlineData(500, "unavailable")]
    [InlineData(200, "unavailable")]
    public async Task UpstreamFailuresDoNotLeakBodyOrBecomeAnEmptyPage(int status, string expected)
    {
        var (versions, _, hub) = Create();
        hub.Status = (HttpStatusCode)status;
        hub.Body = "invalid page";
        var result = await versions.ListAsync(Nginx.Id, Nginx.Image, "hub", 1, "", default);
        Assert.Equal(expected, result!.Status);
        Assert.Empty(result.Tags);
        Assert.False(result.HasMore);
    }

    private static ManagedResourceDto Image(string aliases) =>
        new("image:qa", "test", "Image", "Unused", "", false, new Dictionary<string, string> { ["tags"] = aliases });

    private static object Row(string name, string architecture = "amd64", string os = "linux",
        string status = "active", string imageStatus = "active") =>
        new { name, tag_status = status, images = new[] { new { architecture, os, status = imageStatus } } };

    private static (CatalogVersions, BundledCatalogProviderTests.CatalogAgentProxy, Hub) Create(CatalogApplicationDto? item = null)
    {
        var gateway = DispatchProxy.Create<IAgentGateway, BundledCatalogProviderTests.CatalogAgentProxy>();
        var client = new Hub();
        return (new(new Snapshot(item ?? Nginx), gateway, client), (BundledCatalogProviderTests.CatalogAgentProxy)gateway, client);
    }

    private sealed class Snapshot(CatalogApplicationDto item) : ICatalogProvider
    {
        public Task<CatalogResultDto> GetPopularAsync(CancellationToken cancellationToken) =>
            Task.FromResult(new CatalogResultDto([item], null, true));
    }

    private sealed class Hub : HttpMessageHandler, IHttpClientFactory
    {
        public List<string> Requests { get; } = [];
        public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;
        public string Body { get; set; } = "";
        public HttpClient CreateClient(string name)
        {
            Assert.Equal("DockerHubTags", name);
            return new HttpClient(this, false) { BaseAddress = new Uri("https://hub.docker.com/") };
        }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request.RequestUri!.ToString());
            return Task.FromResult(new HttpResponseMessage(Status) { Content = new StringContent(Body) });
        }
    }
}
