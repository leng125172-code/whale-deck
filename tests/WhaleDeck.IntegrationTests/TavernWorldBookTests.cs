using System.Text;
using System.Text.Json;
using WhaleDeck.Application.Services;

namespace WhaleDeck.IntegrationTests;

public sealed class TavernWorldBookTests
{
    [Theory]
    [InlineData("null")]
    [InlineData("true")]
    [InlineData("{}")]
    [InlineData("[null]")]
    [InlineData("[\"bad-id\"]")]
    [InlineData("[\"00000000-0000-0000-0000-000000000000\"]")]
    [InlineData("[\"a1762f54-c747-4d0f-bbe5-b4c7a464ec07\",\"f91d2440-32a8-4d76-b178-83f2153289d5\"]")]
    public void ChatWorldBookReferencesAreBoundedAndMalformedMetadataHasNoBindingAuthority(string value)
    {
        var header = "{\"chat_metadata\":{\"whaledeck\":{\"worldbook_ids\":" + value + "}}}";
        if (value == "null") Assert.Empty(TavernChatJsonl.StoredWorldBookIds(header));
        else Assert.Throws<ArgumentException>(() => TavernChatJsonl.StoredWorldBookIds(header));
    }

    [Fact]
    public void ImportEditAndExportRetainOpaqueFieldsAndDisplayOrderWithoutExecutingThem()
    {
        const string json = """
            {"name":"原名","description":"说明","scan_depth":7,"vendor":{"keep":true},"entries":{
              "5":{"uid":5,"key":["港湾","/rain/i"],"keysecondary":["风"],"comment":"标题","content":"正文",
                   "displayIndex":1,"order":400,"position":4,"role":2,"depth":3,"probability":71,"vectorized":true,"automationId":"opaque-id"},
              "9":{"uid":9,"key":[],"constant":true,"disable":true,"displayIndex":0,"content":"第二条"}}}
            """;
        var bytes = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(json)).ToArray();
        var draft = TavernWorldBookJson.Read(bytes, "新名");
        Assert.Equal("新名", draft.Name); Assert.Equal([9, 5], draft.Entries!.Select(item => item.Uid));
        Assert.False(draft.Entries![0].Enabled); Assert.True(draft.Entries[0].Constant);
        Assert.Equal(2, draft.Entries[1].Role); Assert.Equal(3, draft.Entries[1].Depth);
        var changed = draft with { Entries = [draft.Entries[1] with { Content = "Edited without losing fields" }, draft.Entries[0]] };
        using var exported = JsonDocument.Parse(TavernWorldBookJson.Write(changed));
        var root = exported.RootElement;
        Assert.Equal(7, root.GetProperty("scan_depth").GetInt32()); Assert.True(root.GetProperty("vendor").GetProperty("keep").GetBoolean());
        var entry = root.GetProperty("entries").GetProperty("5");
        Assert.Equal(71, entry.GetProperty("probability").GetInt32()); Assert.True(entry.GetProperty("vectorized").GetBoolean());
        Assert.Equal("opaque-id", entry.GetProperty("automationId").GetString()); Assert.Equal("Edited without losing fields", entry.GetProperty("content").GetString());
        Assert.Equal(0, entry.GetProperty("displayIndex").GetInt32()); Assert.False(entry.TryGetProperty("Source", out _));
        var restored = TavernWorldBookJson.Read(TavernWorldBookJson.Write(changed), null);
        Assert.Equal(JsonSerializer.Serialize(changed), JsonSerializer.Serialize(restored));
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("{\"name\":\"Book\",\"entries\":[]}")]
    [InlineData("{\"name\":\"Book\",\"entries\":{},\"entries\":{}}")]
    [InlineData("{\"name\":\"Book\",\"entries\":{\"01\":{}}}")]
    [InlineData("{\"name\":\"Book\",\"entries\":{\"-1\":{}}}")]
    [InlineData("{\"name\":\"Book\",\"entries\":{\"0\":{\"uid\":1}}}")]
    [InlineData("{\"name\":\"Book\",\"entries\":{\"0\":{\"content\":\"x\",\"content\":\"y\"}}}")]
    [InlineData("{\"name\":\"Book\",\"entries\":{\"0\":{\"key\":\"bad\"}}}")]
    [InlineData("{\"name\":\"Book\",\"entries\":{\"0\":{\"key\":[\"\"]}}}")]
    [InlineData("{\"name\":\"Book\",\"entries\":{\"0\":{\"key\":[\"same\",\"same\"]}}}")]
    [InlineData("{\"name\":\"Book\",\"entries\":{\"0\":{\"position\":8}}}")]
    [InlineData("{\"name\":\"Book\",\"entries\":{\"0\":{\"role\":3}}}")]
    [InlineData("{\"name\":\"Book\",\"entries\":{\"0\":{\"depth\":1001}}}")]
    [InlineData("{\"name\":\"Book\",\"entries\":{\"0\":{\"selectiveLogic\":4}}}")]
    [InlineData("{\"name\":\"Book\",\"entries\":{\"0\":{\"displayIndex\":-1}}}")]
    [InlineData("{\"name\":\"Book\",\"entries\":{\"0\":{\"constant\":\"true\"}}}")]
    public void InvalidOrAmbiguousDocumentsAreRejectedAtomically(string json) =>
        Assert.Throws<ArgumentException>(() => TavernWorldBookJson.Read(Encoding.UTF8.GetBytes(json), null));

    [Fact]
    public void SizeEntryAndUnicodeLimitsApplyBeforeStorageAndEveryAcceptedNativeDraftCanExport()
    {
        Assert.Throws<ArgumentException>(() => TavernWorldBookJson.Read(new byte[TavernWorldBooks.MaximumBytes + 1], "Book"));
        var entry = new TavernWorldEntry(0, [], [], "", "Content");
        Assert.Throws<ArgumentException>(() => TavernWorldBooks.Validate(new("Book", "", [entry, entry])));
        Assert.Throws<ArgumentException>(() => TavernWorldBooks.Validate(new("Book", "", new TavernWorldEntry[TavernWorldBooks.MaximumEntries + 1])));
        Assert.Throws<ArgumentException>(() => TavernWorldBooks.Validate(new("Book", "", [entry with { Content = "bad\ud800" }])));
        using var source = JsonDocument.Parse("{\"extra\":" + new string('[', 23) + "0" + new string(']', 23) + "}");
        Assert.Throws<ArgumentException>(() => TavernWorldBookJson.Write(new("Book", "", [entry with { Source = source.RootElement.Clone() }])));
        var empty = new TavernWorldBookDraft("Empty", "", []);
        Assert.Empty(TavernWorldBookJson.Read(TavernWorldBookJson.Write(empty), null).Entries!);
    }
}
