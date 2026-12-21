using System.Buffers.Binary;
using WhaleDeck.Agent.Services;
using WhaleDeck.Application.Abstractions;
using WhaleDeck.Application.Models;
using WhaleDeck.Application.Services;
using WhaleDeck.Contracts.Agent.V1;

namespace WhaleDeck.UnitTests.Agent;

public sealed class ApplicationRestoreTrialTests
{
    private static readonly ApplicationRestoreTrial Trial = new(Guid.NewGuid(), Guid.Parse(new string('3', 32)), new string('a', 64), 512);

    private static RegisteredActionRequest Request() => new()
    {
        Action = ApplicationRestoreTrial.Action,
        Resource = new ResourceReference { ResourceType = "applications", ResourceId = "application:demo" },
        Parameters = { { "recordId", Trial.RecordId.ToString() }, { "backupId", Trial.BackupId.ToString("N") },
            { "checksum", Trial.Checksum }, { "archiveBytes", "512" } }
    };

    private sealed class Source(ApplicationBackupExport? backup) : IApplicationBackupExportRepository
    {
        public Task<ApplicationBackupExport?> ResolveAsync(Guid id, DateTimeOffset now, CancellationToken cancellationToken)
            => Task.FromResult(backup);
        public Task AuditAsync(TerminalActor actor, Guid id, Guid? job, string result, CancellationToken cancellationToken)
            => throw new NotSupportedException();
    }

    [Fact]
    public async Task RequiresCurrentRecordAndExactArchive()
    {
        var request = Request();
        Assert.Equal(Trial, ApplicationBackupManager.Parse(request).Trial);
        var source = new ApplicationBackupExport(Trial.RecordId, Trial.BackupId, Guid.NewGuid(), "demo", Trial.Checksum, 512);
        Task<bool> Allowed(ApplicationBackupExport? item) => ApplicationRestoreTrial.AuthorizedAsync(new Source(item),
            "application:demo", request.Parameters, CancellationToken.None);
        Assert.True(await Allowed(source));
        Assert.False(await Allowed(null));
        Assert.False(await Allowed(source with { JobId = Guid.NewGuid() }));
        Assert.False(await Allowed(source with { Id = Guid.NewGuid() }));
        Assert.False(await Allowed(source with { Slug = "other" }));
        Assert.False(await Allowed(source with { Checksum = new string('b', 64) }));
        Assert.False(await Allowed(source with { ArchiveBytes = 513 }));
    }

    [Theory]
    [InlineData("slug", "other")]
    [InlineData("recordId", "00000000-0000-0000-0000-000000000000")]
    [InlineData("backupId", "../other")]
    [InlineData("checksum", "bad")]
    [InlineData("archiveBytes", "0512")]
    [InlineData("archiveBytes", "107374182401")]
    public void RejectsNoncanonicalParameters(string key, string value)
    {
        var request = Request();
        request.Parameters[key] = value;
        Assert.Null(ApplicationRestoreTrial.Parse(request.Parameters));
    }

    [Theory]
    [InlineData(10240, 10239)]
    [InlineData(10240, 10241)]
    [InlineData(10241, 10241)]
    [InlineData(0, 0)]
    [InlineData(143360, 0)]
    public async Task RejectsInvalidExportAndRemovesPartialFiles(int expected, int actual)
    {
        if (!OperatingSystem.IsLinux()) return;
        var frame = new byte[8 + actual];
        BinaryPrimitives.WriteInt64BigEndian(frame, expected);
        using var stream = new MemoryStream(frame);
        string? folder = null;
        var error = await Record.ExceptionAsync(() => ApplicationRestoreRunner.RehearseAsync(new(), "unused", "demo",
            Trial, (path, ct) =>
            {
                folder = Path.GetDirectoryName(path);
                return ApplicationRestoreRunner.SaveAsync(stream, path, Trial.ArchiveBytes, ct);
            }, CancellationToken.None));
        Assert.True(error is InvalidDataException or EndOfStreamException);
        Assert.NotNull(folder);
        Assert.False(Directory.Exists(folder));
    }

    [Fact]
    public async Task CancellationRemovesPrivateCopyAndConcurrentTrialIsRejected()
    {
        using var stop = new CancellationTokenSource();
        string? folder = null;
        async Task<long> Export(string path, CancellationToken token)
        {
            folder = Path.GetDirectoryName(path);
            await File.WriteAllTextAsync(path, "partial", token);
            var busy = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                ApplicationRestoreRunner.RehearseAsync(new(), "unused", "demo", Trial,
                    (_, _) => throw new InvalidOperationException("unexpected export"), token));
            Assert.Equal("RESTORE_TRIAL_BUSY", busy.Message);
            stop.Cancel();
            token.ThrowIfCancellationRequested();
            return 0;
        }
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            ApplicationRestoreRunner.RehearseAsync(new(), "unused", "demo", Trial, Export, stop.Token));
        Assert.NotNull(folder);
        Assert.False(Directory.Exists(folder));
    }

    [Fact]
    public async Task AbruptUnpackerExitRemovesPartialDirectoryWithoutTouchingOtherFiles()
    {
        if (!OperatingSystem.IsLinux()) return;
        var fixture = Directory.CreateTempSubdirectory("wd-trial-interruption-");
        try
        {
            var script = Path.Combine(fixture.FullName, "stop.py");
            var marker = Path.Combine(fixture.FullName, "started");
            await File.WriteAllTextAsync(script, """
                import os, sys
                from pathlib import Path
                root = Path(sys.argv[2]).parent
                copy = root / 'isolated-partial'
                copy.mkdir(mode=0o700)
                (copy / 'partial').write_bytes(b'incomplete')
                Path(__file__).with_name('started').write_text(str(root))
                os._exit(23)
                """);
            string? folder = null;
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                ApplicationRestoreRunner.RehearseAsync(new(), script, "demo", Trial, async (path, token) =>
                {
                    folder = Path.GetDirectoryName(path);
                    await File.WriteAllBytesAsync(path, new byte[10240], token);
                    return 10240;
                }, default));
            Assert.Contains("RESTORE_TRIAL_FAILED", error.Message, StringComparison.Ordinal);
            Assert.NotNull(folder);
            Assert.Equal(folder, await File.ReadAllTextAsync(marker));
            Assert.False(Directory.Exists(folder));
            Assert.True(File.Exists(script));
        }
        finally { fixture.Delete(true); }
    }

    [Fact]
    public async Task ActualExportIsReadBackThenRemoved()
    {
        if (!OperatingSystem.IsLinux() || Environment.UserName == "root") return;
        static string TestsDirectory([System.Runtime.CompilerServices.CallerFilePath] string source = "") =>
            Path.GetFullPath("../..", Path.GetDirectoryName(source)!);
        var tests = TestsDirectory();
        var runner = new BoundedProcessRunner();
        var fixture = Directory.CreateTempSubdirectory();
        try
        {
            var data = await runner.RunAsync("/usr/bin/python3", ["-IB", "-c", """
                import sys, shutil
                sys.path.insert(0, sys.argv[1])
                from test_platform_application_restore import IsolatedRestoreTests
                case = IsolatedRestoreTests()
                try:
                    case.setUp()
                    bundle = case.make_bundle()
                    shutil.copyfile(bundle, sys.argv[2])
                    print(case.digest, case.archive.stat().st_size)
                finally:
                    case.doCleanups()
                """, tests, Path.Combine(fixture.FullName, "bundle")], null, TimeSpan.FromMinutes(1), "FIXTURE", CancellationToken.None);
            var fields = data.StandardOutput.Trim().Split(' ');
            var trial = Trial with { Checksum = fields[0], ArchiveBytes = long.Parse(fields[1], System.Globalization.CultureInfo.InvariantCulture) };
            var frame = File.ReadAllBytes(Path.Combine(fixture.FullName, "bundle"));
            string? folder = null;
            async Task<long> Export(string path, CancellationToken token)
            {
                folder = Path.GetDirectoryName(path);
                using var stream = new MemoryStream();
                var header = new byte[8];
                BinaryPrimitives.WriteInt64BigEndian(header, frame.Length);
                stream.Write(header);
                stream.Write(frame);
                stream.Position = 0;
                return await ApplicationRestoreRunner.SaveAsync(stream, path, trial.ArchiveBytes, token);
            }
            var script = Path.Combine(tests, "../deploy/applications/restore_isolated.py");
            var receipt = await ApplicationRestoreRunner.RehearseAsync(runner, script, "demo", trial, Export, CancellationToken.None);
            Assert.True(trial.Matches(receipt));
            Assert.False(Trial.Matches(receipt));
            Assert.False(trial.Matches(receipt.Replace("true", "false", StringComparison.Ordinal)));
            Assert.False(trial.Matches(receipt.Insert(1, "\"path\":\"private\",")));
            Assert.NotNull(folder);
            Assert.False(Directory.Exists(folder));
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                ApplicationRestoreRunner.RehearseAsync(runner, script, "demo", Trial, Export, CancellationToken.None));
            Assert.False(Directory.Exists(folder));
        }
        finally { fixture.Delete(true); }
    }
}
