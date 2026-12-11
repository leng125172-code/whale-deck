using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using WhaleDeck.Application.Services;
using WhaleDeck.Infrastructure;

namespace WhaleDeck.IntegrationTests;

[Collection("Tavern regex settings resource budget")]
public sealed class TavernTemplateCatalogTests
{
    [Fact]
    public void EveryFixedUpstreamFileIsPresentUnmodifiedValidAndRoundTripsThroughTheCSharpCodec()
    {
        using var inventory = JsonDocument.Parse(Assembly.GetExecutingAssembly().GetManifestResourceStream(
            "WhaleDeck.IntegrationTests.Fixtures.TavernTemplateCatalog.inventory.json")!);
        var catalog = new TavernBuiltinTemplateCatalog(); var snapshot = catalog.Read(default);
        Assert.Equal(inventory.RootElement.GetProperty("revision").GetString(), snapshot.Revision);
        var files = inventory.RootElement.GetProperty("files").EnumerateArray().ToDictionary(row => row.GetProperty("path").GetString()!);
        Assert.Equal(85, files.Count); Assert.Equal(85, snapshot.Entries.Length);
        Assert.Equal(34, snapshot.Entries.Count(row => row.Kind == "context"));
        Assert.Equal(38, snapshot.Entries.Count(row => row.Kind == "instruct"));
        Assert.Equal(13, snapshot.Entries.Count(row => row.Kind == "sysprompt"));
        var parser = new TavernStorySyntaxParser();
        foreach (var entry in snapshot.Entries)
        {
            var file = files[entry.Path]; var bytes = catalog.Open(entry.Id, default);
            Assert.Equal(file.GetProperty("bytes").GetInt32(), bytes.Length);
            Assert.Equal(file.GetProperty("sha256").GetString(), Convert.ToHexStringLower(SHA256.HashData(bytes)));
            Assert.Equal(file.GetProperty("sha256").GetString(), entry.Sha256);
            var id = Guid.ParseExact(Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes("SillyTavern/" + entry.Path)))[..32], "N");
            Assert.Equal(id, entry.Id);
            if (entry.Kind == "context")
            {
                var preset = TavernTemplatePresetJson.ReadContext(entry.Id, bytes);
                using var syntax = parser.Parse(preset.Definition.StoryString, default);
                Assert.Equal(entry.Name, preset.Name);
                Assert.Equal(preset.Definition, TavernTemplatePresetJson.ReadContext(entry.Id, TavernTemplatePresetJson.Write(preset)).Definition);
            }
            else if (entry.Kind == "instruct")
            {
                var preset = TavernTemplatePresetJson.ReadInstruct(entry.Id, bytes);
                Assert.Equal(entry.Name, preset.Name);
                Assert.Equal(preset.Definition, TavernTemplatePresetJson.ReadInstruct(entry.Id, TavernTemplatePresetJson.Write(preset)).Definition);
            }
            else
            {
                var preset = TavernTemplatePresetJson.ReadSystemPrompt(entry.Id, bytes);
                Assert.Equal(entry.Name, preset.Name);
                Assert.Equal(preset.Definition, TavernTemplatePresetJson.ReadSystemPrompt(entry.Id, TavernTemplatePresetJson.Write(preset)).Definition);
            }
        }
    }

    [Fact]
    public void CatalogCopiesCannotMutateItsSourceAndCancellationAndUnknownIdsAreRejected()
    {
        var catalog = new TavernBuiltinTemplateCatalog(); var first = catalog.Read(default).Entries[0];
        var original = catalog.Open(first.Id, default); var copy = catalog.Open(first.Id, default); copy[0] = 0;
        Assert.Equal(original, catalog.Open(first.Id, default));
        catalog.Read(default).Entries[0] = first with { Name = "mutated" };
        Assert.Equal(first, catalog.Read(default).Entries[0]);
        Assert.Throws<KeyNotFoundException>(() => catalog.Open(Guid.Empty, default));
        using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
        Assert.Throws<OperationCanceledException>(() => catalog.Read(cancelled.Token));
        Assert.Throws<OperationCanceledException>(() => catalog.Open(first.Id, cancelled.Token));
    }
}
