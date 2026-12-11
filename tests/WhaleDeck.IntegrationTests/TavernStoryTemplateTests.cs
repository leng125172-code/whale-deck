using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using WhaleDeck.Application.Services;
using WhaleDeck.Infrastructure;

namespace WhaleDeck.IntegrationTests;

[Collection("Tavern regex settings resource budget")]
public sealed class TavernStoryTemplateTests
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    [Fact]
    public void CanonicalSyntaxAndCSharpRenderingMatchActualStoryFunctionHelpersAndMacroCallOrder()
    {
        using var fixture = JsonDocument.Parse(Assembly.GetExecutingAssembly()
            .GetManifestResourceStream("WhaleDeck.IntegrationTests.Fixtures.TavernStoryTemplate.upstream.json")!);
        Assert.Equal("4.7.9", fixture.RootElement.GetProperty("handlebarsVersion").GetString());
        var cases = fixture.RootElement.GetProperty("cases"); Assert.Equal(402, cases.GetArrayLength());
        var parser = new TavernStorySyntaxParser(); var renderer = new TavernStoryTemplate(parser);
        var failures = new List<string>(); var index = 0;
        foreach (var row in cases.EnumerateArray())
        {
            var input = row.GetProperty("input").Deserialize<OracleInput>(Json)!;
            var before = JsonSerializer.Serialize(input, Json); var calls = new List<string>();
            string Expand(string text)
            {
                calls.Add(text);
                return text.Replace("{{user}}", input.Fields.User, StringComparison.OrdinalIgnoreCase)
                    .Replace("{{char}}", input.Fields.Character, StringComparison.OrdinalIgnoreCase)
                    .Replace("{{trim}}", "<TRIM>", StringComparison.OrdinalIgnoreCase);
            }
            var expected = row.GetProperty("expected");
            var errorExpected = expected.TryGetProperty("error", out _);
            try
            {
                var actual = renderer.Render(input.Template, input.Fields, new() { Enabled = input.Instruct.Enabled,
                    Wrap = input.Instruct.Wrap, StoryStringSuffix = input.Instruct.StoryStringSuffix }, input.Position, Expand);
                if (errorExpected || actual.Content != expected.GetProperty("content").GetString() ||
                    !JsonElement.DeepEquals(JsonSerializer.SerializeToElement(actual.MissingFields, Json), expected.GetProperty("missingFields")))
                    failures.Add($"{index}: {input.Template} -> {JsonSerializer.Serialize(actual, Json)}; expected {expected.GetRawText()}");
            }
            catch (ArgumentException error)
            {
                if (!errorExpected) failures.Add($"{index}: {input.Template} -> {error.Message}; expected {expected.GetRawText()}");
            }
            if (!JsonElement.DeepEquals(JsonSerializer.SerializeToElement(calls, Json), expected.GetProperty("calls")))
                failures.Add($"{index}: macro calls {JsonSerializer.Serialize(calls, Json)} != {expected.GetProperty("calls").GetRawText()}");
            Assert.Equal(before, JsonSerializer.Serialize(input, Json)); index++;
        }
        Assert.True(failures.Count == 0, $"Story differences: {failures.Count}\n" + string.Join("\n", failures.Take(20)));
    }

    [Fact]
    public void ParserCarriesFixedLibraryAndFullLicenseAndReturnsOnlySyntax()
    {
        using var library = typeof(TavernStorySyntaxParser).Assembly.GetManifestResourceStream("WhaleDeck.Handlebars.4.7.9.js")!;
        Assert.Equal("b942e021f95685bc22345b93929849f28e2f95e2e6d0aba63c4651fefc26e185", Convert.ToHexStringLower(SHA256.HashData(library)));
        var license = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "licenses", "Handlebars", "LICENSE.txt"));
        Assert.Equal("e1955f622a2386195a4b67a1f30b9e88fde5cfb3fa95da46afdc4093bb9d0c5c", Convert.ToHexStringLower(SHA256.HashData(license)));
        using var parsed = new TavernStorySyntaxParser().Parse("{{lookup this 'constructor'}}", CancellationToken.None);
        Assert.Equal("Program", parsed.RootElement.GetProperty("type").GetString());
        Assert.False(parsed.RootElement.TryGetProperty("loc", out _));
    }

    [Fact]
    public void InvalidUnicodeInputBoundsAndCancellationRejectBeforeAnyMacroCallback()
    {
        var calls = 0; string Expand(string text) { calls++; return text; }
        var renderer = new TavernStoryTemplate(new TavernStorySyntaxParser());
        Assert.Equal("TAVERN_STORY_INVALID", Assert.Throws<ArgumentException>(() => renderer.Render("\ud800", new(), new(), 0, Expand)).Message);
        Assert.Equal("TAVERN_STORY_LIMIT", Assert.Throws<ArgumentException>(() => renderer.Render(new string('x', 65537), new(), new(), 0, Expand)).Message);
        Assert.Equal("TAVERN_STORY_INVALID", Assert.Throws<ArgumentException>(() => renderer.Render("", new(Description: "\udc00"), new(), 0, Expand)).Message);
        using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
        Assert.Throws<OperationCanceledException>(() => renderer.Render("{{description}}", new(), new(), 0, Expand, cancelled.Token));
        Assert.Equal(0, calls);
    }

    [Fact]
    public void IndentedPartialsAndRepeatedFieldsRejectBeforeAllocatingUnboundedOutput()
    {
        const string repeated = "{{#each this}}{{@root.description}}{{/each}}";
        var parser = new TavernStorySyntaxParser();
        var source = "{{#*inline \"p\"}}{{description}}{{/inline}}\n" + new string(' ', 4096) + "{{>p}}";
        using var ast = parser.Parse(source, CancellationToken.None);
        var renderer = new TavernStoryTemplate(new CapturedSyntax(ast.RootElement.GetRawText()));
        var field = string.Concat(Enumerable.Repeat("X\n", 16384));
        var before = GC.GetAllocatedBytesForCurrentThread();
        Assert.Equal("TAVERN_STORY_LIMIT", Assert.Throws<ArgumentException>(() => renderer.Render(source, new(Description: field), new(), 0, text => text)).Message);
        Assert.True(GC.GetAllocatedBytesForCurrentThread() - before < 128 * 1024 * 1024);
        using var repeats = parser.Parse(repeated, CancellationToken.None);
        var expanded = new TavernStoryTemplate(new CapturedSyntax(repeats.RootElement.GetRawText()));
        var many = new string('x', TavernStoryTemplate.MaximumOutputBytes);
        Assert.Equal("TAVERN_STORY_LIMIT", Assert.Throws<ArgumentException>(() => expanded.Render(repeated, new(Description: many), new(), 0, text => text)).Message);
    }

    [Fact]
    public void RecursivePartialsEmptyExpansionTreesAndDeepSyntaxHaveNoPartialSuccess()
    {
        var renderer = new TavernStoryTemplate(new TavernStorySyntaxParser());
        Assert.Equal("TAVERN_STORY_LIMIT", Assert.Throws<ArgumentException>(() => renderer.Render(
            "{{#*inline \"p\"}}{{>p}}{{/inline}}{{>p}}", new(), new(), 0, text => text)).Message);
        var source = "{{#*inline \"p0\"}}{{/inline}}";
        for (var i = 1; i < 22; i++) source += "{{#*inline \"p" + i + "\"}}{{>p" + (i - 1) + "}}{{>p" + (i - 1) + "}}{{/inline}}";
        source += "{{>p21}}";
        Assert.Equal("TAVERN_STORY_LIMIT", Assert.Throws<ArgumentException>(() => renderer.Render(source, new(), new(), 0, text => text)).Message);
        var deep = string.Concat(Enumerable.Repeat("{{#if description}}", 512)) + "x" + string.Concat(Enumerable.Repeat("{{/if}}", 512));
        Assert.Equal("TAVERN_STORY_LIMIT", Assert.Throws<ArgumentException>(() => renderer.Render(deep, new(Description: "yes"), new(), 0, text => text)).Message);
    }

    [Fact]
    public void LateOrCancelledMacroCallbacksNeverReturnSuccessfulContent()
    {
        var renderer = new TavernStoryTemplate(new TavernStorySyntaxParser());
        using var cancel = new CancellationTokenSource();
        Assert.Throws<OperationCanceledException>(() => renderer.Render("{{unknown}}", new(), new(), 0,
            text => { cancel.Cancel(); return text; }, cancel.Token));
        Assert.Equal("TAVERN_STORY_LIMIT", Assert.Throws<ArgumentException>(() => renderer.Render("plain", new(), new(), 0,
            text => { Thread.Sleep(2100); return text; })).Message);
    }

    private sealed class CapturedSyntax(string json) : ITavernStorySyntaxParser
    {
        public JsonDocument Parse(string sourceText, CancellationToken token) { token.ThrowIfCancellationRequested(); return JsonDocument.Parse(json); }
    }
    private sealed record OracleInput(string Template, TavernStoryFields Fields, OracleInstruct Instruct, int Position);
    private sealed record OracleInstruct(bool Enabled, bool Wrap, [property: JsonPropertyName("story_string_suffix")] string StoryStringSuffix);
}
