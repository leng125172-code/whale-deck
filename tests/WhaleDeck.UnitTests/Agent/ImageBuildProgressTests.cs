using System.IO.Pipelines;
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
    public async Task ReportsSilentStepAfterBurstWithoutRepeatingIt()
    {
        var pipe = new Pipe();
        await using var input = pipe.Reader.AsStream();
        var steps = new List<string>();
        var first = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var last = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var observation = ImageBuildProgress.ObserveAsync(input, phase =>
        {
            steps.Add(phase);
            if (phase == "BuildStep:COPY:1/3") first.TrySetResult();
            if (phase == "BuildStep:RUN:3/3") last.TrySetResult();
        }, TimeSpan.FromMilliseconds(30), deadline.Token);
        await pipe.Writer.WriteAsync(Encoding.UTF8.GetBytes(Vertex("[1/3] COPY x y") + "\n"), deadline.Token);
        await first.Task.WaitAsync(deadline.Token);
        var burst = Vertex("[2/3] WORKDIR /private") + "\n" + Vertex("[3/3] RUN private command") + "\n";
        await pipe.Writer.WriteAsync(Encoding.UTF8.GetBytes(burst), deadline.Token);
        await last.Task.WaitAsync(deadline.Token);
        await Task.Delay(100, deadline.Token);
        await pipe.Writer.CompleteAsync();
        Assert.Null(await observation);
        Assert.Equal("BuildStep:COPY:1/3", steps.First());
        Assert.Equal("BuildStep:RUN:3/3", steps.Last());
        Assert.Equal(steps.Distinct(), steps);
    }

    [Fact]
    public async Task DrainsPipeIfWritingProgressFails()
    {
        var pipe = new Pipe();
        await using var input = pipe.Reader.AsStream();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var attempted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var observation = ImageBuildProgress.ObserveAsync(input, _ =>
        {
            attempted.TrySetResult();
            throw new IOException();
        }, TimeSpan.FromMilliseconds(10), deadline.Token);
        await pipe.Writer.WriteAsync(Encoding.UTF8.GetBytes(Vertex("[1/1] RUN x") + "\n"), deadline.Token);
        await attempted.Task.WaitAsync(deadline.Token);
        await pipe.Writer.WriteAsync(new byte[90000], deadline.Token);
        await pipe.Writer.CompleteAsync();
        await Assert.ThrowsAsync<IOException>(() => observation);
    }
}
