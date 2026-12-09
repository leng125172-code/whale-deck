using System.Text.Json;
using System.Text.Json.Nodes;
using WhaleDeck.Application.Services;

namespace WhaleDeck.IntegrationTests;

public sealed class TavernCharacterBookTests
{
    internal const string Book = """
        {"name":"内嵌书","description":"原说明","scan_depth":6,"token_budget":456,"recursive_scanning":true,
         "extensions":{"vendor":{"root":true}},"vendor_root":[1,2],"entries":[
         {"id":8,"keys":["灯塔","/rain/i"],"secondary_keys":["海"],"comment":"标题","content":"原正文",
          "enabled":true,"constant":true,"selective":true,"insertion_order":456,"position":"before_char",
          "name":"未映射的名字","priority":17,"vendor_entry":{"keep":true},
          "extensions":{"display_index":1,"position":4,"depth":2,"role":2,"selectiveLogic":3,"probability":37,
            "scan_depth":8,"match_whole_words":true,"outlet_name":"slot","vendor":{"entry":true}}},
         {"id":2,"keys":[],"content":"停用正文","enabled":false,"insertion_order":10,"position":"after_char",
          "extensions":{"display_index":0}}]}
        """;

    [Fact]
    public void EmbeddedBookRoundTripsOpaqueFieldsAndTypedEditsWithoutExecutingConfiguration()
    {
        using var json = JsonDocument.Parse(Book);
        var draft = TavernCharacterBook.Read(json.RootElement, "私有副本");
        Assert.Equal([2, 8], draft.Entries!.Select(entry => entry.Uid));
        Assert.False(draft.Entries![0].Enabled);
        var entry = draft.Entries[1];
        Assert.Equal(4, entry.Position); Assert.Equal(2, entry.Depth); Assert.Equal(2, entry.Role); Assert.Equal(3, entry.SelectiveLogic);
        Assert.True(entry.Constant); Assert.True(entry.Selective);
        var revised = draft with { Description = "新说明", Entries = [entry with { Content = "新正文", Position = 7, Depth = 9, Role = 1 }, draft.Entries[0]] };
        // A standard world-book file remains a lossless intermediate format.
        var saved = TavernWorldBookJson.Read(TavernWorldBookJson.Write(revised), null);
        var cardBook = TavernCharacterBook.Write(saved);
        Assert.Equal("私有副本", cardBook["name"]!.GetValue<string>());
        Assert.Equal(456, cardBook["token_budget"]!.GetValue<int>());
        Assert.True(cardBook["extensions"]!["vendor"]!["root"]!.GetValue<bool>());
        var exported = cardBook["entries"]![0]!;
        Assert.Equal(8, exported["id"]!.GetValue<int>()); Assert.Equal("新正文", exported["content"]!.GetValue<string>());
        Assert.Equal(17, exported["priority"]!.GetValue<int>());
        Assert.True(exported["vendor_entry"]!["keep"]!.GetValue<bool>());
        Assert.True(exported["extensions"]!["vendor"]!["entry"]!.GetValue<bool>());
        Assert.Equal(37, exported["extensions"]!["probability"]!.GetValue<int>());
        Assert.Equal(7, exported["extensions"]!["position"]!.GetValue<int>());
        Assert.Equal(9, exported["extensions"]!["depth"]!.GetValue<int>());
        Assert.Equal(1, exported["extensions"]!["role"]!.GetValue<int>());
        Assert.Equal(0, exported["extensions"]!["display_index"]!.GetValue<int>());
        Assert.False(cardBook["entries"]![1]!["enabled"]!.GetValue<bool>());
    }

    [Fact]
    public void NewEntryReusingADeletedUidDoesNotResurrectMetadataWhileCopiesCarryTheirOwnProvenance()
    {
        using var json = JsonDocument.Parse(Book);
        var draft = TavernCharacterBook.Read(json.RootElement, "副本");
        var original = draft.Entries!.Single(entry => entry.Uid == 8);
        var changed = draft with { Entries = [new(8, [], [], "", "全新条目"), original with { Uid = 42 }] };
        var output = TavernCharacterBook.Write(changed)["entries"]!.AsArray();
        Assert.Null(output[0]!["priority"]); Assert.Null(output[0]!["vendor_entry"]);
        Assert.Equal(42, output[1]!["id"]!.GetValue<int>());
        Assert.Equal(17, output[1]!["priority"]!.GetValue<int>());
        Assert.Equal(2, output.Count);
    }

    [Fact]
    public void ExportUsesAnExplicitPrimaryAndUnbindingRemovesTheOldEmbeddedBookAndLink()
    {
        var source = "{\"character_book\":" + Book + ",\"extensions\":{\"world\":\"old-name\",\"other\":true}}";
        var card = TavernCharacterCard.Write(new("角色", "", "", "", "", [], ""), source);
        Assert.Equal(card, TavernCharacterBook.Apply(card, null, false));
        using var json = JsonDocument.Parse(Book);
        var primary = new TavernWorldBook(Guid.NewGuid(), 7, TavernCharacterBook.Read(json.RootElement, "当前主书"), DateTimeOffset.UtcNow);
        using var bound = JsonDocument.Parse(TavernCharacterBook.Apply(card, primary, true));
        var data = bound.RootElement.GetProperty("data");
        Assert.Equal("当前主书", data.GetProperty("character_book").GetProperty("name").GetString());
        Assert.Equal("当前主书", data.GetProperty("extensions").GetProperty("world").GetString());
        Assert.True(data.GetProperty("extensions").GetProperty("other").GetBoolean());
        using var unbound = JsonDocument.Parse(TavernCharacterBook.Apply(card, null, true));
        Assert.False(unbound.RootElement.GetProperty("data").TryGetProperty("character_book", out _));
        Assert.False(unbound.RootElement.GetProperty("data").GetProperty("extensions").TryGetProperty("world", out _));
        Assert.True(unbound.RootElement.GetProperty("data").GetProperty("extensions").GetProperty("other").GetBoolean());
    }

    [Fact]
    public void ExportRefusesAnUnimportableCardWithoutDroppingFieldsOrIncreasingMetadataLimits()
    {
        var entries = Enumerable.Range(0, 40).Select(uid => new TavernWorldEntry(uid, [], [], "", new string('x', 16000))).ToArray();
        var book = new TavernWorldBook(Guid.NewGuid(), 1, new("Large valid book", "", entries), DateTimeOffset.UtcNow);
        _ = TavernWorldBookJson.Write(book.Draft);
        var card = TavernCharacterCard.Write(new("角色", "", "", "", "", [], ""), null);
        var error = Assert.Throws<ArgumentException>(() => TavernCharacterBook.Apply(card, book, true));
        Assert.Equal("TAVERN_CHARACTER_CARD_METADATA_TOO_LARGE", error.Message);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("{\"entries\":{}}")]
    [InlineData("{\"entries\":[null]}")]
    [InlineData("{\"extensions\":null,\"entries\":[]}")]
    [InlineData("{\"entries\":[{\"keys\":[],\"content\":\"x\",\"enabled\":\"true\",\"insertion_order\":1}]}")]
    [InlineData("{\"entries\":[{\"id\":-1,\"keys\":[],\"content\":\"x\",\"enabled\":true,\"insertion_order\":1}]}")]
    [InlineData("{\"entries\":[{\"keys\":[],\"content\":\"x\",\"enabled\":true,\"insertion_order\":1,\"position\":\"invalid\"}]}")]
    [InlineData("{\"entries\":[{\"keys\":[],\"content\":\"x\",\"enabled\":true,\"insertion_order\":1,\"extensions\":{\"depth\":1001}}]}")]
    [InlineData("{\"entries\":[],\"entries\":[]}")]
    public void AmbiguousMalformedOrOutOfRangeEmbeddedBooksAreRejected(string input)
    {
        using var json = JsonDocument.Parse(input);
        Assert.Throws<ArgumentException>(() => TavernCharacterBook.Read(json.RootElement, "Book"));
    }
}
