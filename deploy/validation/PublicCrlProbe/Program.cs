using System.Text.Json;
using WhaleDeck.Application.Sites;
using WhaleDeck.Infrastructure.Sites;

// The caller independently verifies the captured DER lists with OpenSSL.
if (args.Length != 1 || !Directory.Exists(args[0])) throw new ArgumentException("PUBLIC_CRL_CASE_REQUIRED");
var clock = TimeProvider.System;
using var transport = new WebsiteCertificateCrlSource();
var source = new Capture(transport, args[0]);
var path = new WebsiteCrlPathCheck(new(clock), new(clock), source, clock);
var pem = await File.ReadAllTextAsync(Path.Combine(args[0], "chain.pem"));
var report = await path.CheckAsync(pem, _ => Task.CompletedTask, default);
Console.WriteLine(JsonSerializer.Serialize(report, new JsonSerializerOptions(JsonSerializerDefaults.Web)));

internal sealed class Capture(WebsiteCertificateCrlSource source, string directory) : IWebsiteCertificateCrlSource
{
    private int index;

    public async Task<byte[]> FetchAsync(Uri address, CancellationToken token)
    {
        var bytes = await source.FetchAsync(address, token);
        await using var output = File.Open(Path.Combine(directory, $"list-{index++}.der"), FileMode.CreateNew, FileAccess.Write);
        await output.WriteAsync(bytes, token);
        return bytes;
    }
}
