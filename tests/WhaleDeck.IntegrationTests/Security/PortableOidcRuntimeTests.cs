using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using WhaleDeck.Api.Controllers;

namespace WhaleDeck.IntegrationTests.Security;

public sealed class PortableOidcRuntimeTests
{
    [Fact]
    public async Task ActualApiSelectsConfiguredProfilesAndKeepsHostAndAnonymousApiGuards()
    {
        var root = Directory.CreateTempSubdirectory("whaledeck-instance-oidc-");
        var passed = false;
        try
        {
            var script = Path.Combine(root.FullName, "validate.py");
            await using (var source = typeof(PortableOidcRuntimeTests).Assembly.GetManifestResourceStream("WhaleDeck.IntegrationTests.Fixtures.InstanceOidcRuntime.py"))
            await using (var target = File.Create(script))
                await source!.CopyToAsync(target);
            var evidence = Directory.CreateDirectory(Path.Combine(root.FullName, "evidence"));
            var api = typeof(AuthController).Assembly.Location;
            var start = new ProcessStartInfo("python3") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            foreach (var argument in new[] { script, "--api", api, "--dotnet", Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet", "--work-root", evidence.FullName })
                start.ArgumentList.Add(argument);
            using var process = Process.Start(start)!;
            var output = process.StandardOutput.ReadToEndAsync();
            var errors = process.StandardError.ReadToEndAsync();
            using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(3));
            try { await process.WaitForExitAsync(deadline.Token); }
            catch (OperationCanceledException) { process.Kill(entireProcessTree: true); await process.WaitForExitAsync(); throw; }
            Assert.True(process.ExitCode == 0, $"Isolated API OIDC fixture failed; evidence retained at {root.FullName}. {await errors}");
            using var result = JsonDocument.Parse(await output);
            Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(await File.ReadAllBytesAsync(api))), result.RootElement.GetProperty("apiSha256").GetString());
            Assert.False(result.RootElement.GetProperty("realIdentityAuthentication").GetBoolean());
            Assert.Equal("loopback-only", result.RootElement.GetProperty("network").GetString());
            var profiles = result.RootElement.GetProperty("profiles").EnumerateArray().ToArray();
            Assert.Equal(4, profiles.Length);
            Assert.All(profiles, profile =>
            {
                Assert.True(profile.GetProperty("apiStopped").GetBoolean());
                Assert.Equal(400, profile.GetProperty("unknownHost").GetInt32());
                Assert.Equal(2, profile.GetProperty("requests").GetArrayLength());
                Assert.Equal(4, profile.GetProperty("metadata").GetArrayLength());
            });
            passed = true;
        }
        finally
        {
            if (passed) root.Delete(recursive: true);
        }
    }
}
