using System.Diagnostics;
using Javbuddy.Services.Ffmpeg;
using Javbuddy.Tests.TestSupport;
using NSubstitute;

namespace Javbuddy.Tests.Services.Ffmpeg;

public class FfmpegGateTests
{
    [Fact]
    public async Task EnterAsync_WaitsForAFreeSlot_AndGivesItBackOnDispose()
    {
        var gate = new FfmpegGate(1);
        var first = await gate.EnterAsync(CancellationToken.None);

        var second = gate.EnterAsync(CancellationToken.None);
        await Task.Delay(50);
        Assert.False(second.IsCompleted);

        first.Dispose();
        first.Dispose(); // a second dispose must not hand out an extra slot
        using var secondSlot = await second.WaitAsync(TimeSpan.FromSeconds(5));

        var third = gate.EnterAsync(CancellationToken.None);
        await Task.Delay(50);
        Assert.False(third.IsCompleted);
    }

    [Fact]
    public async Task EnterAsync_CancelledWhileWaiting_Throws()
    {
        var gate = new FfmpegGate(1);
        using var held = await gate.EnterAsync(CancellationToken.None);
        using var cts = new CancellationTokenSource(50);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => gate.EnterAsync(cts.Token));
    }

    [Fact]
    public void Lanes_AreSeparate()
    {
        Assert.NotSame(FfmpegGate.Long, FfmpegGate.Short);
    }

    [Theory]
    [InlineData("still", false)]
    [InlineData("preview", false)]
    [InlineData("clip-trickplay", false)]
    [InlineData("trickplay", true)]
    [InlineData("scene-detection", true)]
    public async Task ClientRuns_TakeTheirLane_SoShortWorkDoesNotWaitBehindALongDecode(string job, bool longLane)
    {
        if (OperatingSystem.IsWindows()) return;
        var dir = Directory.CreateTempSubdirectory("javbuddy-ffmpeg-lane-test-").FullName;
        try
        {
            var script = Path.Combine(dir, "ffmpeg");
            await File.WriteAllTextAsync(script, "#!/bin/sh\nexit 0\n");
            File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            var resolver = Substitute.For<IFfmpegBinaryResolver>();
            resolver.FfmpegPath.Returns(script);
            var longGate = new FfmpegGate(1);
            var shortGate = new FfmpegGate(1);
            var client = TestServices.FfmpegClient(resolver, longGate, shortGate);
            // The other lane is busy (say, a two-hour trickplay); the job must still run.
            using var busy = await (longLane ? shortGate : longGate).EnterAsync(CancellationToken.None);

            Task run = job switch
            {
                "still" => client.ExtractStillWebpAsync("in.mp4", 0, leftEyeOnly: false, "out.webp"),
                "preview" => client.ExtractPreviewVideoAsync("in.mp4", 0, 5, leftEyeOnly: false, "out.webm"),
                "clip-trickplay" => client.GenerateTrickplayAsync("in.mp4",
                    new FfmpegTrickplayRequest(1, 320, 180, 10, 10, false, false, StartSeconds: 60, LengthSeconds: 30), dir, TimeSpan.FromSeconds(30), progress: null),
                "trickplay" => client.GenerateTrickplayAsync("in.mp4",
                    new FfmpegTrickplayRequest(10, 320, 180, 10, 10, false, false), dir, TimeSpan.FromHours(2), progress: null),
                _ => client.DetectSceneSignalsAsync("in.mp4", TimeSpan.FromHours(2), progress: null),
            };
            await run.WaitAsync(TimeSpan.FromSeconds(5));

            // And its own lane is the one it waits on.
            using var own = await (longLane ? longGate : shortGate).EnterAsync(CancellationToken.None);
            Task second = longLane
                ? client.DetectSceneSignalsAsync("in.mp4", TimeSpan.FromHours(2), progress: null)
                : client.ExtractStillWebpAsync("in.mp4", 0, leftEyeOnly: false, "out.webp");
            await Task.Delay(50);
            Assert.False(second.IsCompleted);
            own.Dispose();
            await second.WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Theory]
    [InlineData("chapter-remux")]
    [InlineData("dts2pts-repair")]
    [InlineData("clip-export")]
    [InlineData("vr-merge")]
    public async Task UngatedRemuxes_DoNotWaitOnEitherGate(string job)
    {
        if (OperatingSystem.IsWindows()) return;
        var dir = Directory.CreateTempSubdirectory("javbuddy-ffmpeg-ungated-test-").FullName;
        try
        {
            var script = Path.Combine(dir, "ffmpeg");
            await File.WriteAllTextAsync(script, "#!/bin/sh\nexit 0\n");
            File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            var resolver = Substitute.For<IFfmpegBinaryResolver>();
            resolver.FfmpegPath.Returns(script);
            var longGate = new FfmpegGate(1);
            var shortGate = new FfmpegGate(1);
            var client = TestServices.FfmpegClient(resolver, longGate, shortGate);
            using var busyLong = await longGate.EnterAsync(CancellationToken.None);
            using var busyShort = await shortGate.EnterAsync(CancellationToken.None);

            var run = job switch
            {
                "chapter-remux" => client.RemuxWithChaptersAsync("in.mp4", ";FFMETADATA1\n", "out.mp4", TimeSpan.FromMinutes(10), progress: null),
                "clip-export" => client.ExportClipCopyAsync("in.mp4", 0, 5, "mp4", "out.mp4"),
                "vr-merge" => client.ConcatWithChaptersAsync(
                    new FfmpegConcatRequest([new FfmpegConcatPart("a.mp4", "A", 1_000_000), new FfmpegConcatPart("b.mp4", "B", 1_000_000)], "out.mp4"), progress: null),
                _ => client.RemuxDts2PtsAsync("in.mp4", new FfprobeMediaInfo { VideoStreamCount = 1 }, "out.mp4", TimeSpan.FromMinutes(10), progress: null),
            };
            var result = await run.WaitAsync(TimeSpan.FromSeconds(5));

            Assert.True(result.Success, result.ErrorMessage);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task ClientRuns_InOneLane_RunOneAtATime()
    {
        if (OperatingSystem.IsWindows()) return;
        var dir = Directory.CreateTempSubdirectory("javbuddy-ffmpeg-gate-test-").FullName;
        try
        {
            // Each fake ffmpeg appends "start"/"end" around a short sleep; with one slot the lines must alternate.
            var log = Path.Combine(dir, "log.txt");
            var script = Path.Combine(dir, "ffmpeg");
            await File.WriteAllTextAsync(script, $"#!/bin/sh\necho start >> '{log}'\nsleep 0.3\necho end >> '{log}'\nexit 0\n");
            File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            var resolver = Substitute.For<IFfmpegBinaryResolver>();
            resolver.FfmpegPath.Returns(script);
            var gate = new FfmpegGate(1);

            var results = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ =>
                TestServices.FfmpegClient(resolver, shortGate: gate).ExtractStillWebpAsync("in.mp4", 0, leftEyeOnly: false, "out.webp")));

            Assert.All(results, r => Assert.True(r.Success, r.ErrorMessage));
            Assert.Equal(["start", "end", "start", "end", "start", "end"], await File.ReadAllLinesAsync(log));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task RunAsync_AsksFfmpegForErrorsOnly_WithoutStats()
    {
        if (OperatingSystem.IsWindows()) return;
        var dir = Directory.CreateTempSubdirectory("javbuddy-ffmpeg-loglevel-test-").FullName;
        try
        {
            var script = Path.Combine(dir, "ffmpeg");
            await File.WriteAllTextAsync(script, "#!/bin/sh\necho \"$*\" >&2\nexit 1\n");
            File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            var resolver = Substitute.For<IFfmpegBinaryResolver>();
            resolver.FfmpegPath.Returns(script);

            var result = await TestServices.FfmpegClient(resolver).ExtractStillWebpAsync("in.mp4", 0, leftEyeOnly: false, "out.webp");

            Assert.Contains("-loglevel error -nostats", result.ErrorMessage);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task ProbeAsync_Cancelled_KillsFfprobe()
    {
        if (OperatingSystem.IsWindows()) return;
        var dir = Directory.CreateTempSubdirectory("javbuddy-ffprobe-cancel-test-").FullName;
        try
        {
            var pidFile = Path.Combine(dir, "pid");
            var script = Path.Combine(dir, "ffprobe");
            await File.WriteAllTextAsync(script, $"#!/bin/sh\necho $$ > '{pidFile}'\nexec sleep 30\n");
            File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            var resolver = Substitute.For<IFfmpegBinaryResolver>();
            resolver.FfprobePath.Returns(script);
            using var cts = new CancellationTokenSource();

            var probe = TestServices.FfmpegClient(resolver).ProbeAsync("in.mp4", cts.Token);
            await WaitForAsync(() => File.Exists(pidFile) && new FileInfo(pidFile).Length > 0, "ffprobe to write its pid");
            var pid = int.Parse((await File.ReadAllTextAsync(pidFile)).Trim());
            await cts.CancelAsync();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => probe);
            await WaitForAsync(() => !Directory.Exists($"/proc/{pid}") || HasExited(pid), $"ffprobe (pid {pid}) to exit");
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task ProbeAsync_HungFfprobe_TimesOutKillsItAndReturnsNull()
    {
        if (OperatingSystem.IsWindows()) return;
        var dir = Directory.CreateTempSubdirectory("javbuddy-ffprobe-timeout-test-").FullName;
        try
        {
            var pidFile = Path.Combine(dir, "pid");
            var script = Path.Combine(dir, "ffprobe");
            await File.WriteAllTextAsync(script, $"#!/bin/sh\necho $$ > '{pidFile}'\nexec sleep 30\n");
            File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            var resolver = Substitute.For<IFfmpegBinaryResolver>();
            resolver.FfprobePath.Returns(script);
            var timeouts = new FfmpegTimeouts(TimeSpan.FromMilliseconds(300), TimeSpan.FromMinutes(2));

            var result = await TestServices.FfmpegClient(resolver, timeouts: timeouts).ProbeAsync("in.mp4").WaitAsync(TimeSpan.FromSeconds(10));

            Assert.Null(result);
            var pid = int.Parse((await File.ReadAllTextAsync(pidFile)).Trim());
            await WaitForAsync(() => !Directory.Exists($"/proc/{pid}") || HasExited(pid), $"ffprobe (pid {pid}) to exit");
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task ShortRun_HungFfmpeg_TimesOutFailsAndReleasesTheGateSlot()
    {
        if (OperatingSystem.IsWindows()) return;
        var dir = Directory.CreateTempSubdirectory("javbuddy-ffmpeg-timeout-test-").FullName;
        try
        {
            var pidFile = Path.Combine(dir, "pid");
            var script = Path.Combine(dir, "ffmpeg");
            // The first run hangs; once it has been killed the second finds the pid file and exits at once.
            await File.WriteAllTextAsync(script, $"#!/bin/sh\nif [ -e '{pidFile}' ]; then exit 0; fi\necho $$ > '{pidFile}'\nexec sleep 30\n");
            File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            var resolver = Substitute.For<IFfmpegBinaryResolver>();
            resolver.FfmpegPath.Returns(script);
            var gate = new FfmpegGate(1, FfmpegGate.ShortName);
            var timeouts = new FfmpegTimeouts(TimeSpan.FromMinutes(1), TimeSpan.FromMilliseconds(300));
            var client = TestServices.FfmpegClient(resolver, shortGate: gate, timeouts: timeouts);

            var first = await client.ExtractStillWebpAsync("in.mp4", 0, leftEyeOnly: false, "out.webp").WaitAsync(TimeSpan.FromSeconds(10));
            var second = await client.ExtractStillWebpAsync("in.mp4", 0, leftEyeOnly: false, "out.webp").WaitAsync(TimeSpan.FromSeconds(10));

            Assert.False(first.Success);
            Assert.Contains("timed out", first.ErrorMessage);
            Assert.True(second.Success);
            var pid = int.Parse((await File.ReadAllTextAsync(pidFile)).Trim());
            await WaitForAsync(() => !Directory.Exists($"/proc/{pid}") || HasExited(pid), $"ffmpeg (pid {pid}) to exit");
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void ForClip_ScalesTheShortLimitWithTheClipLength()
    {
        var timeouts = new FfmpegTimeouts(TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(2));

        Assert.Equal(TimeSpan.FromMinutes(2), timeouts.ForClip(0));
        Assert.Equal(TimeSpan.FromMinutes(2), timeouts.ForClip(-5));
        // A 15-minute highlight, the longest that gets its own trickplay, has 2 hours on top of the short limit.
        Assert.Equal(TimeSpan.FromMinutes(122), timeouts.ForClip(900));
    }

    [Fact]
    public async Task ShortRun_CallerCancelsBeforeTimeout_StillThrowsCancellation()
    {
        if (OperatingSystem.IsWindows()) return;
        var dir = Directory.CreateTempSubdirectory("javbuddy-ffmpeg-cancel-vs-timeout-").FullName;
        try
        {
            var script = Path.Combine(dir, "ffmpeg");
            await File.WriteAllTextAsync(script, "#!/bin/sh\nexec sleep 30\n");
            File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            var resolver = Substitute.For<IFfmpegBinaryResolver>();
            resolver.FfmpegPath.Returns(script);
            using var cts = new CancellationTokenSource(200);

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                TestServices.FfmpegClient(resolver, shortGate: new FfmpegGate(1)).ExtractStillWebpAsync("in.mp4", 0, leftEyeOnly: false, "out.webp", cts.Token).WaitAsync(TimeSpan.FromSeconds(10)));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    /// <summary>A killed process shows as Z (zombie), then briefly as X (dead) while it is reaped.</summary>
    private static bool HasExited(int pid)
    {
        try
        {
            var stat = File.ReadAllText($"/proc/{pid}/stat");
            return stat.Contains(") Z ", StringComparison.Ordinal) || stat.Contains(") X ", StringComparison.Ordinal);
        }
        catch (IOException)
        {
            return true;
        }
    }

    /// <summary>Returns on the first true result: the condition is not evaluated again.</summary>
    private static async Task WaitForAsync(Func<bool> condition, string description)
    {
        var timeout = TimeSpan.FromSeconds(10);
        var elapsed = Stopwatch.StartNew();
        while (!condition())
        {
            if (elapsed.Elapsed >= timeout) Assert.Fail($"Timed out after {timeout.TotalSeconds} s waiting for {description}.");
            await Task.Delay(50);
        }
    }
}
