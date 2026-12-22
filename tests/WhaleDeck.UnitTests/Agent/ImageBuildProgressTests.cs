using System.Text;
using System.Text.Json;
using WhaleDeck.Agent.Services;

namespace WhaleDeck.UnitTests.Agent;

public sealed class ImageBuildProgressTests
{
    private static string Vertex(string name, string? error = null) =>
        JsonSerializer.Serialize(new { vertexes = new[] { new { started = "now", name, error } } });

    [Fact]
    public async Task OnlyStartedStepsWithKnownInstructionsAreReported()
    {
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(string.Join('\n',
            new string('x', 8190), Vertex("[private-stage 1/4] RUN private command"),
            Vertex("[internal] load metadata"), Vertex("[5/4] COPY x y"),
            Vertex("[2/4] PRIVATE x"), Vertex("[2/4] COPY private /target", "private failure"),
            Vertex("[3/4] RUN something", "second failure"))));
        var steps = new List<string>();
        var failure = await ImageBuildProgress.ReadAsync(input, steps.Add, default);
        Assert.Equal(["BuildStep:RUN:1/4"], steps);
        Assert.Equal("BuildStep:COPY:2/4", failure);
    }

    [Fact]
    public async Task SkipsMalformedOversizeAndCompletedRecordsAndReadsFinalLine()
    {
        var input = string.Join('\n', "unexpected diagnostic", "{", "[]", "null",
            """{"vertexes":[{},{"name":"[1/1] RUN x"},{"name":"[1/1] RUN x","started":"x","completed":"y"}]}""",
            Vertex("[1/2] COPY " + new string('x', 70000)), Vertex("[2/2] WORKDIR /private"));
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(input));
        var steps = new List<string>();
        Assert.Null(await ImageBuildProgress.ReadAsync(stream, steps.Add, default));
        Assert.Equal(["BuildStep:WORKDIR:2/2"], steps);
    }

    [Fact]
    public async Task DrainsPipeIfWritingProgressFails()
    {
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(Vertex("[1/1] RUN x") + "\n" + new string('x', 90000)));
        await Assert.ThrowsAsync<IOException>(() => ImageBuildProgress.ReadAsync(input, _ => throw new IOException(), default));
        Assert.Equal(input.Length, input.Position);
    }
}
