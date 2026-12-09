using System.Text;
using System.Text.Json.Nodes;
using WhaleDeck.Application.Services;

namespace WhaleDeck.IntegrationTests;

public sealed class TavernForeignChatTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 9, 2, 0, 0, TimeSpan.Zero);

    public static TheoryData<string, string> Formats => new()
    {
        { "ooba", """{"data_visible":[["你好","回复"]],"custom":{"note":"保留"}}""" },
        { "agnai", """{"messages":[{"userId":"original-user","msg":"你好","custom":42},{"msg":"回复"}],"custom":{"note":"保留"}}""" },
        { "risu", """{"type":"risuChat","data":{"message":[{"role":"user","data":"你好","time":1760000000123,"name":"旅人"},{"role":"char","data":"回复"}]},"custom":{"note":"保留"}}""" },
        { "kobold", """{"savedsettings":{"chatname":"旅人","chatopponent":"角色||$||其他"},"prompt":"{{[INPUT]}}你好","actions":["{{[OUTPUT]}}回复"],"custom":{"note":"保留"}}""" },
        { "cai", """{"histories":{"histories":[{"msgs":[{"src":{"is_human":true},"text":"你好","custom":"原字段"},{"src":{"is_human":false},"text":"回复"}]}]},"custom":{"note":"保留"}}""" }
    };

    [Theory, MemberData(nameof(Formats))]
    public async Task FormatsPreserveOrderRolesMetadataAndStableRetryDigest(string format, string json)
    {
        var archive = await Read(json, format);
        Assert.Equal(["你好", "回复"], archive.Messages.Select(message => message.Text));
        Assert.Equal(["user", "character"], archive.Messages.Select(message => message.Speaker));
        var header = JsonNode.Parse(archive.HeaderJson)!;
        Assert.Equal("保留", header["chat_metadata"]!["whaledeck_source"]!["metadata"]!["custom"]!["note"]!.GetValue<string>());
        Assert.Equal(archive.Digest, (await Read(json, format, now: Now.AddHours(1))).Digest);
        Assert.NotEqual(archive.Digest, (await Read(json + " ", format)).Digest);
        if (format == "risu")
        {
            Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(1760000000123), archive.Messages[0].CreatedAtUtc);
            Assert.Equal("旅人", JsonNode.Parse(archive.Messages[0].SourceJson)!["name"]!.GetValue<string>());
        }
        if (format == "agnai")
            Assert.Equal(42, JsonNode.Parse(archive.Messages[0].SourceJson)!["extra"]!["whaledeck_source"]!["custom"]!.GetValue<int>());
    }

    [Fact]
    public async Task MultipleCaiHistoriesRequireExplicitSelectionAndKeepSelectionProvenance()
    {
        const string json = """{"histories":{"histories":[{"id":"first","msgs":[{"src":{"is_human":true},"text":"第一段"}]},{"id":"second","msgs":[{"src":{"is_human":false},"text":"第二段"}]}]}}""";
        Assert.Equal("TAVERN_CHAT_HISTORY_REQUIRED", (await Assert.ThrowsAsync<ArgumentException>(() => Read(json, "cai"))).Message);
        var first = await Read(json, "cai", 0);
        var second = await Read(json, "cai", 1);
        Assert.Equal("第二段", Assert.Single(second.Messages).Text);
        Assert.NotEqual(first.Digest, second.Digest);
        var source = JsonNode.Parse(second.HeaderJson)!["chat_metadata"]!["whaledeck_source"]!;
        Assert.Equal(2, source["selection"]!["history_count"]!.GetValue<int>());
        Assert.Equal("second", source["selection"]!["metadata"]!["id"]!.GetValue<string>());
        Assert.Null(source["metadata"]!["histories"]!["histories"]);
        await Assert.ThrowsAsync<ArgumentException>(() => Read(json, "cai", 2));
    }

    [Theory]
    [InlineData("ooba", "{\"data_visible\":[[\"only one\"]]}")]
    [InlineData("ooba", "{\"data_visible\":[[7,\"reply\"]]}")]
    [InlineData("agnai", "{\"messages\":[{\"msg\":false}]}")]
    [InlineData("risu", "{\"type\":\"risuChat\",\"data\":{\"message\":[{\"role\":\"system\",\"data\":\"hidden\"}]}}")]
    [InlineData("risu", "{\"type\":\"risuChat\",\"data\":{\"message\":[{\"role\":\"user\",\"time\":9223372036854775807}]}}")]
    [InlineData("cai", "{\"histories\":{\"histories\":[{\"msgs\":[{\"text\":\"no speaker\"}]}]}}")]
    [InlineData("kobold", "{\"savedsettings\":{},\"actions\":[{}]}")]
    [InlineData("unknown", "{}")]
    public async Task UnsupportedOrDamagedRecordsAreRejected(string format, string json)
        => await Assert.ThrowsAsync<ArgumentException>(() => Read(json, format));

    [Fact]
    public async Task EmptyMessagesSurviveAndNonPrintableOrOversizeMessagesAreRejected()
    {
        var archive = await Read("{\"messages\":[{\"msg\":\"\"}]}", "agnai");
        Assert.Equal("", Assert.Single(archive.Messages).Text);
        foreach (var text in new[] { "\0", new string('x', TavernConversations.MessageLimit + 1) })
        {
            var json = new JsonObject { ["messages"] = new JsonArray(new JsonObject { ["msg"] = text }) }.ToJsonString();
            await Assert.ThrowsAsync<ArgumentException>(() => Read(json, "agnai"));
        }
        await Assert.ThrowsAsync<ArgumentException>(() => Read("{\"messages\":[]}", "agnai", 0));
        await Assert.ThrowsAsync<ArgumentException>(() => Read("{\"histories\":{\"histories\":[]}}", "cai", -1));
    }

    [Fact]
    public async Task ImportLimitsApplyToMessageCountRawBytesAndConvertedArchive()
    {
        var tooMany = "{\"messages\":[" + string.Join(',', Enumerable.Repeat("{\"msg\":\"\"}", TavernChatJsonl.MaximumMessages + 1)) + "]}";
        Assert.Equal("TAVERN_CHAT_ARCHIVE_LIMIT", (await Assert.ThrowsAsync<ArgumentException>(() => Read(tooMany, "agnai"))).Message);
        var tooLarge = new string(' ', TavernChatJsonl.MaximumBytes + 1);
        Assert.Equal("TAVERN_CHAT_ARCHIVE_LIMIT", (await Assert.ThrowsAsync<ArgumentException>(() => Read(tooLarge, "agnai"))).Message);
        // UTF-8 source is under the upload limit, but escaped preserved metadata exceeds the output limit.
        var expanded = "{\"messages\":[],\"custom\":\"" + new string('界', 3 * 1024 * 1024) + "\"}";
        Assert.True(Encoding.UTF8.GetByteCount(expanded) < TavernChatJsonl.MaximumBytes);
        Assert.Equal("TAVERN_CHAT_ARCHIVE_LIMIT", (await Assert.ThrowsAsync<ArgumentException>(() => Read(expanded, "agnai"))).Message);
        using var invalidUtf8 = new MemoryStream([0xff, 0xfe]);
        await Assert.ThrowsAsync<ArgumentException>(() => TavernForeignChat.ReadAsync(invalidUtf8, "agnai", null, Now, CancellationToken.None));
    }

    private static async Task<TavernChatArchive> Read(string json, string format, int? history = null, DateTimeOffset? now = null)
    {
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(json));
        return await TavernForeignChat.ReadAsync(input, format, history, now ?? Now, CancellationToken.None);
    }
}
