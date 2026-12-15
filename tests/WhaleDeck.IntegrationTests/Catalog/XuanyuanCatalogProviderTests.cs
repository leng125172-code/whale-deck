using System.Reflection;
using WhaleDeck.Application.Models;
using WhaleDeck.Infrastructure.Catalog;

namespace WhaleDeck.IntegrationTests.Catalog;

public sealed class XuanyuanCatalogProviderTests
{
    [Fact]
    public void PopularPageParserRecognizesCurrentLocalizedRepositoryLinks()
    {
        const string html = """
            <h3>第1名：<a href="/zh/r/vllm/vllm-openai">vllm/vllm-openai</a></h3>
            <h3>第2名：<a href="/zh/r/library/mysql">library/mysql</a></h3>
            <h3>第3名：<a href="https://xuanyuan.cloud/zh/r/library/nginx">library/nginx</a></h3>
            """;
        var method = typeof(XuanyuanCatalogProvider).GetMethod("Parse", BindingFlags.Static | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("Catalog parser was not found.");

        var parsed = Assert.IsAssignableFrom<IEnumerable<CatalogApplicationDto>>(method.Invoke(null, [html])).ToArray();

        Assert.Equal(3, parsed.Length);
        Assert.Equal("vllm-vllm-openai", parsed[0].Id);
        Assert.Equal("vllm/vllm-openai", parsed[0].Image);
        Assert.Equal("library/mysql", parsed[1].Image);
        Assert.Equal("library/nginx", parsed[2].Image);
        Assert.Equal("nginx-rootless", parsed[2].TemplateId);
        Assert.Equal("xuanyuan", parsed[1].TemplateId);
    }

    private static CatalogApplicationDto[] FromPage(string html)
    {
        var method = typeof(XuanyuanCatalogProvider).GetMethod("Parse", BindingFlags.Static | BindingFlags.NonPublic)!;
        return Assert.IsAssignableFrom<IEnumerable<CatalogApplicationDto>>(method.Invoke(null, [html])).ToArray();
    }

    [Fact]
    public void KeepsEveryRepositoryInRankOrderAndDeduplicatesIconAndTitle()
    {
        var html = string.Concat(Enumerable.Range(1, 20).Select(n =>
            $"<a href='/zh/r/library/tool-{n}'><img></a><a href='/zh/r/library/tool-{n}'>name</a>"));
        var result = FromPage(html);
        Assert.Equal(20, result.Length);
        Assert.Equal("library/tool-20", result[^1].Image);
        Assert.All(result, item => Assert.Equal("xuanyuan", item.Source));
    }

    [Fact]
    public void HomeShowsOnlyFirstSixRecommendationsWithoutTruncatingTheMarket()
    {
        var rows = FromPage(string.Concat(Enumerable.Range(1, 20).Select(n => $"<a href='/r/library/tool-{n}'>item</a>")));
        var catalog = new CatalogResultDto(
            [rows[0] with { Source = "bundled" }, rows[1] with { Source = "site-example" }, .. rows], null, false);
        Assert.Equal(rows.Take(6), catalog.Recommendations());
        Assert.Equal(22, catalog.Applications.Count);
    }

    [Fact]
    public void IgnoresUnknownRegistriesAndMalformedNamesAndKeepsDistinctSlugs()
    {
        var longName = "tools/" + new string('x', 90);
        var result = FromPage($"""
            <a href="/zh/r/other.invalid/app">Other</a>
            <a href="/zh/r/localhost/app">Local</a>
            <a href="/zh/r/lib/../item">Invalid</a>
            <a href="/zh/r/lib/item:tag">Tagged</a>
            <a href="/zh/r/team/app-v1">A</a>
            <a href="/zh/r/team-app/v1">B</a>
            <a href="/zh/r/{longName}">Long</a>
            """);
        Assert.Equal(3, result.Length);
        Assert.Equal(3, result.Select(item => item.Id).Distinct().Count());
        Assert.All(result, item => Assert.InRange(item.Id.Length, 1, 64));
    }

    [Fact]
    public void OversizePageCannotSilentlyReplaceTheLastCompleteCatalog()
    {
        var html = string.Concat(Enumerable.Range(1, 257).Select(n => $"<a href='/r/example/{n}'>item</a>"));
        Assert.Empty(FromPage(html));
    }
}
