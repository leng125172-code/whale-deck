using System.Text.Json;
using System.Text.Json.Nodes;
using WhaleDeck.Application.Services;

namespace WhaleDeck.IntegrationTests;

public sealed class TavernAuthorNoteMetadataTests
{
    [Fact]
    public void FreezesOnlyMissingFieldsAndPreservesOpaqueHeaderAndExplicitDisabledValues()
    {
        const string header = """{"root_vendor":{"x":[1,"中"]},"chat_metadata":{"note_prompt":"","note_interval":0,"note_depth":null,"vendor":{"nested":true},"whaledeck":{"title":"保留"}}}""";
        var defaults = new TavernAuthorNoteDraft("default {{char}}", 7, 2, 8, 1);
        var frozen = TavernAuthorNoteMetadata.FreezeDefaults(header, defaults);
        Assert.Equal(new("", 0, 2, 8, 1), TavernAuthorNoteMetadata.Read(frozen));
        Assert.Equal(new("", 0, 2, 8, 1), TavernAuthorNoteMetadata.Read(frozen, new("later", 1, 0, 0, 2)));
        var source = JsonNode.Parse(header)!; var result = JsonNode.Parse(frozen)!;
        Assert.True(JsonNode.DeepEquals(source["root_vendor"], result["root_vendor"]));
        Assert.True(JsonNode.DeepEquals(source["chat_metadata"]!["vendor"], result["chat_metadata"]!["vendor"]));
        Assert.True(JsonNode.DeepEquals(source["chat_metadata"]!["whaledeck"], result["chat_metadata"]!["whaledeck"]));
        Assert.Equal("保留", JsonNode.Parse(header)!["chat_metadata"]!["whaledeck"]!["title"]!.GetValue<string>());
        Assert.DoesNotContain("later", frozen, StringComparison.Ordinal);
    }

    [Fact]
    public void ReadsLegacyAbsenceWithoutWritingAndAllowsExplicitRepairOfKnownMalformedFields()
    {
        Assert.Equal(new(), TavernAuthorNoteMetadata.Read(null));
        Assert.Equal(new("new", 3, 2, 7, 1), TavernAuthorNoteMetadata.Read(
            TavernAuthorNoteMetadata.FreezeDefaults(null, new("new", 3, 2, 7, 1))));
        const string old = """{"chat_metadata":{"vendor":42,"note_interval":"not an integer"}}""";
        Assert.Throws<ArgumentException>(() => TavernAuthorNoteMetadata.Read(old));
        var repaired = TavernAuthorNoteMetadata.Write(old, new("literal {{user}}", 0, 0, 0, 0));
        Assert.Equal(new("literal {{user}}", 0, 0, 0, 0), TavernAuthorNoteMetadata.Read(repaired));
        using var parsed = JsonDocument.Parse(repaired);
        Assert.Equal(42, parsed.RootElement.GetProperty("chat_metadata").GetProperty("vendor").GetInt32());
        Assert.Contains("not an integer", old, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("null")]
    [InlineData("{")]
    [InlineData("{\"chat_metadata\":[]}")]
    [InlineData("{\"chat_metadata\":{\"note_prompt\":false}}")]
    [InlineData("{\"chat_metadata\":{\"note_interval\":1.5}}")]
    [InlineData("{\"chat_metadata\":{\"note_role\":3}}")]
    [InlineData("{\"chat_metadata\":{\"note_position\":-1}}")]
    public void DoesNotCoerceMalformedOrUnsupportedMetadata(string header)
    {
        var error = Assert.Throws<ArgumentException>(() => TavernAuthorNoteMetadata.Read(header));
        Assert.Equal("TAVERN_AUTHOR_NOTE_INVALID", error.Message);
    }

    [Fact]
    public void HeaderAndNoteLimitsAndCancellationKeepTheOriginalInputIntact()
    {
        const string source = """{"chat_metadata":{"vendor":"unchanged"}}""";
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() => TavernAuthorNoteMetadata.Read(source, token: cancellation.Token));
        Assert.Throws<OperationCanceledException>(() => TavernAuthorNoteMetadata.Write(source, new(), cancellation.Token));
        Assert.Throws<OperationCanceledException>(() => TavernAuthorNoteMetadata.FreezeDefaults(source, new(), cancellation.Token));
        Assert.Throws<ArgumentException>(() => TavernAuthorNoteMetadata.Write(source, new("\0")));
        var tooLarge = new string('a', TavernChatJsonl.MaximumBytes + 1);
        Assert.Equal("TAVERN_AUTHOR_NOTE_LIMIT", Assert.Throws<ArgumentException>(() => TavernAuthorNoteMetadata.Read(tooLarge)).Message);
        var nearLimit = "{\"chat_metadata\":{\"vendor\":\"" + new string('x', TavernChatJsonl.MaximumBytes - 100) + "\"}}";
        Assert.Equal("TAVERN_AUTHOR_NOTE_LIMIT", Assert.Throws<ArgumentException>(() =>
            TavernAuthorNoteMetadata.Write(nearLimit, new(new string('a', 500)))).Message);
        Assert.Equal("unchanged", JsonNode.Parse(source)!["chat_metadata"]!["vendor"]!.GetValue<string>());
    }
}
