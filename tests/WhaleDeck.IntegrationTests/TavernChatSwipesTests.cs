using System.Text.Json.Nodes;
using WhaleDeck.Application.Services;

namespace WhaleDeck.IntegrationTests;

public sealed class TavernChatSwipesTests
{
    private const string Source = """
        {"mes":"原回复","swipes":["原回复","备用回复",""],"swipe_id":0,"custom":{"keep":true},
         "send_date":"original-date","gen_started":"start-zero","extra":{"custom":"original"},
         "swipe_info":[{"custom":"first"},{"send_date":"second-date","gen_finished":"finish-one","extra":{"custom":"second"}},{}]}
        """;

    [Fact]
    public void SelectionPreservesEachCandidatesMetadataAndReturnsToTheOriginal()
    {
        Assert.Equal(new TavernMessageSwipes(3, 0), TavernChatSwipes.Describe(Source, "character", "原回复"));
        var selected = TavernChatSwipes.Select(Source, "character", "原回复", 1);
        Assert.Equal("备用回复", selected.Text);
        var json = JsonNode.Parse(selected.Source)!;
        Assert.Equal(1, json["swipe_id"]!.GetValue<int>());
        Assert.Equal("second-date", json["send_date"]!.GetValue<string>());
        Assert.Equal("second", json["extra"]!["custom"]!.GetValue<string>());
        Assert.Null(json["gen_started"]);
        Assert.Equal("first", json["swipe_info"]![0]!["custom"]!.GetValue<string>());
        Assert.True(json["custom"]!["keep"]!.GetValue<bool>());
        var original = TavernChatSwipes.Select(selected.Source, "character", selected.Text, 0);
        var restored = JsonNode.Parse(original.Source)!;
        Assert.Equal("原回复", original.Text);
        Assert.Equal("original-date", restored["send_date"]!.GetValue<string>());
        Assert.Equal("original", restored["extra"]!["custom"]!.GetValue<string>());
        Assert.Null(restored["gen_finished"]);
    }

    [Fact]
    public void EditingUpdatesOnlyTheSelectedCandidateAndKeepsTheOthers()
    {
        var selected = TavernChatSwipes.Select(Source, "character", "原回复", 1);
        var edited = TavernChatSwipes.Edit(selected.Source, "character", selected.Text, "编辑后的备用回复");
        var json = JsonNode.Parse(edited!)!;
        Assert.Equal("编辑后的备用回复", json["mes"]!.GetValue<string>());
        Assert.Equal("编辑后的备用回复", json["swipes"]![1]!.GetValue<string>());
        Assert.Equal("原回复", json["swipes"]![0]!.GetValue<string>());
        var empty = TavernChatSwipes.Select(edited, "character", "编辑后的备用回复", 2);
        Assert.Equal("", empty.Text);
        Assert.Equal(new TavernMessageSwipes(3, 2), TavernChatSwipes.Describe(empty.Source, "character", ""));
    }

    [Fact]
    public void EarlierEditedMainTextBecomesAnIndependentCandidateWithoutDiscardingSourceText()
    {
        var description = TavernChatSwipes.Describe(Source, "character", "旧版编辑正文");
        Assert.Equal(new TavernMessageSwipes(4, 3), description);
        var selected = TavernChatSwipes.Select(Source, "character", "旧版编辑正文", 1);
        var json = JsonNode.Parse(selected.Source)!;
        Assert.Equal("原回复", json["swipes"]![0]!.GetValue<string>());
        Assert.Equal("旧版编辑正文", json["swipes"]![3]!.GetValue<string>());
        Assert.Equal("旧版编辑正文", TavernChatSwipes.Select(selected.Source, "character", selected.Text, 3).Text);
    }

    [Theory]
    [InlineData("{\"swipes\":[42]}")]
    [InlineData("{\"swipes\":[\"text\"],\"swipe_info\":{\"custom\":true}}")]
    [InlineData("{\"swipes\":[\"text\"],\"swipe_info\":[false]}")]
    [InlineData("{\"swipes\":[\"text\"],\"swipe_info\":[{\"extra\":\"unsupported\"}]}")]
    [InlineData("{\"swipes\":[\"\\u0000\"]}")]
    [InlineData("{\"swipes\":[]}")]
    [InlineData("{\"swipes\":{}}")]
    [InlineData("not-json")]
    public void UnsupportedMetadataStaysOpaqueAndCannotBeActivated(string source)
    {
        Assert.Null(TavernChatSwipes.Describe(source, "character", "text"));
        Assert.Equal(source, TavernChatSwipes.Edit(source, "character", "text", "edited"));
        Assert.Throws<ArgumentException>(() => TavernChatSwipes.Select(source, "character", "text", 0));
    }

    [Fact]
    public void UserMessagesAndInvalidIndicesCannotSwitchCandidates()
    {
        Assert.Null(TavernChatSwipes.Describe(Source, "user", "原回复"));
        Assert.Throws<ArgumentException>(() => TavernChatSwipes.Select(Source, "user", "原回复", 1));
        Assert.Throws<ArgumentException>(() => TavernChatSwipes.Select(Source, "character", "原回复", -1));
        Assert.Throws<ArgumentException>(() => TavernChatSwipes.Select(Source, "character", "原回复", 3));
        var tooMany = new JsonObject
        {
            ["swipes"] = new JsonArray(Enumerable.Range(0, TavernChatSwipes.MaximumCandidates + 1)
                .Select(_ => (JsonNode?)JsonValue.Create("text")).ToArray())
        }.ToJsonString();
        Assert.Null(TavernChatSwipes.Describe(tooMany, "character", "text"));
        var tooLong = new JsonObject { ["swipes"] = new JsonArray(new string('x', TavernConversations.MessageLimit + 1)) }.ToJsonString();
        Assert.Null(TavernChatSwipes.Describe(tooLong, "character", "text"));
    }
}
