using System.Diagnostics;
using Javbuddy.Services.Ffmpeg;
using Javbuddy.Services.Metrics;
using Javbuddy.Services.VideoRepair;
using Javbuddy.Services.VrMerge;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace Javbuddy.E2ETests.Flows;

/// <summary>The VR merge run with the real ffmpeg on generated parts, one of them cut in half. ffmpeg reports success for
/// that. No browser: like <see cref="VideoRepairCoverArtTests"/> it is here because CI installs ffmpeg for this project
/// only. The fixtures need an ffmpeg with libx264 and libx265 on the PATH.</summary>
public sealed class VrMergeTruncatedPartTests : IDisposable
{
    private readonly string folder = Directory.CreateTempSubdirectory("javbuddy-vr-merge-").FullName;
    private readonly string journalFolder = Directory.CreateTempSubdirectory("javbuddy-vr-merge-journal-").FullName;
    private readonly JavbuddyMetrics metrics = new(TimeProvider.System);

    private string OutputPath => Path.Combine(folder, Path.GetFileName(folder) + ".mp4");

    public void Dispose()
    {
        metrics.Dispose();
        Directory.Delete(folder, recursive: true);
        Directory.Delete(journalFolder, recursive: true);
    }

    // H.264 in MP4: ffmpeg stops at the cut, so everything after it is missing. HEVC in MP4 and any MKV: ffmpeg goes on with
    // the next part where the cut one claims to end, so unless it was the last part the merged file has its full length.
    [Theory]
    [InlineData("libx264", "mp4", 0)]
    [InlineData("libx264", "mp4", 2)]
    [InlineData("libx265", "mp4", 0)]
    [InlineData("libx265", "mp4", 1)]
    [InlineData("libx265", "mp4", 2)]
    [InlineData("libx264", "mkv", 0)]
    [InlineData("libx264", "mkv", 2)]
    public async Task Merge_WithATruncatedPart_IsRefusedAndNamesIt(string encoder, string extension, int truncated)
    {
        for (var i = 1; i <= 3; i++) await CreatePartAsync($"part_{i}.{extension}", encoder, videoSeconds: 6, audioSeconds: 6);
        var damaged = Path.Combine(folder, $"part_{truncated + 1}.{extension}");
        using (var stream = File.OpenWrite(damaged)) stream.SetLength(stream.Length / 2);
        var before = Snapshot();

        var (candidate, result) = await MergeAsync();

        // The cut part still claims its full length, so nothing shows before the merge.
        Assert.All(candidate.Parts, p => Assert.InRange(p.DurationSeconds, 5.9, 6.2));
        Assert.False(result.Success);
        Assert.Contains("failed verification", result.ErrorMessage);
        Assert.Contains($"\"{Path.GetFileName(damaged)}\"", result.ErrorMessage);
        Assert.Equal(before, Snapshot()); // every part as it was, and neither a merged nor a staging file
    }

    [Theory]
    [InlineData("libx264", "mp4")]
    [InlineData("libx265", "mp4")]
    [InlineData("libx264", "mkv")]
    public async Task Merge_OfManyHealthyParts_WithDifferentAudioAndVideoLengths_Succeeds(string encoder, string extension)
    {
        await CreatePartAsync($"part_1.{extension}", encoder, videoSeconds: 3, audioSeconds: 5);
        await CreatePartAsync($"part_2.{extension}", encoder, videoSeconds: 5, audioSeconds: 3);
        for (var i = 3; i <= 12; i++) File.Copy(Path.Combine(folder, $"part_{2 - (i % 2)}.{extension}"), Path.Combine(folder, $"part_{i}.{extension}"));

        var (candidate, result) = await MergeAsync();

        Assert.Equal(12, candidate.Parts.Count);
        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(OutputPath, result.MergedFilePath);
        Assert.True(File.Exists(OutputPath));
    }

    [Fact]
    public async Task Merge_OfPartsCutWithoutReencoding_Succeeds()
    {
        // Such a part keeps the video from the keyframe before its start, hidden, so the merged file is longer than the sum.
        await CreatePartAsync("source.mp4", "libx264", videoSeconds: 10, audioSeconds: 10);
        await RunFfmpegAsync("-ss", "3.1", "-i", Path.Combine(folder, "source.mp4"), "-c", "copy", Path.Combine(folder, "part_1.mp4"));
        File.Delete(Path.Combine(folder, "source.mp4"));
        for (var i = 2; i <= 4; i++) File.Copy(Path.Combine(folder, "part_1.mp4"), Path.Combine(folder, $"part_{i}.mp4"));

        var (_, result) = await MergeAsync();

        Assert.True(result.Success, result.ErrorMessage);
    }

    [Fact]
    public async Task Merge_OfPartsWithASubtitleThatOutlastsTheVideo_Succeeds()
    {
        await CreatePartsWithSubtitleAsync("mp4", "mov_text");

        var (_, result) = await MergeAsync();

        Assert.True(result.Success, result.ErrorMessage);
    }

    [Fact]
    public async Task Merge_OfMkvPartsWithSrtSubtitles_IsRefused_BecauseTheyWouldBeLost()
    {
        await CreatePartsWithSubtitleAsync("mkv", "copy");
        var before = Snapshot();

        var (_, result) = await MergeAsync();

        Assert.False(result.Success);
        Assert.Contains("embedded subtitles (subrip)", result.ErrorMessage);
        Assert.Equal(before, Snapshot());
    }

    /// <summary>Two equal parts of four seconds with a subtitle that ends after nine.</summary>
    private async Task CreatePartsWithSubtitleAsync(string extension, string subtitleCodec)
    {
        await CreatePartAsync($"source.{extension}", "libx264", videoSeconds: 4, audioSeconds: 4);
        var subtitles = Path.Combine(folder, "subtitles.srt");
        await File.WriteAllTextAsync(subtitles, "1\n00:00:01,000 --> 00:00:09,000\nHello\n");
        await RunFfmpegAsync("-i", Path.Combine(folder, $"source.{extension}"), "-i", subtitles, "-map", "0", "-map", "1", "-c", "copy", "-c:s", subtitleCodec, Path.Combine(folder, $"part_1.{extension}"));
        File.Delete(Path.Combine(folder, $"source.{extension}"));
        File.Copy(Path.Combine(folder, $"part_1.{extension}"), Path.Combine(folder, $"part_2.{extension}"));
    }

    private async Task<(VrMergeCandidate Candidate, VrMergeResult Result)> MergeAsync()
    {
        var resolver = new FfmpegBinaryResolver(new ConfigurationBuilder().AddEnvironmentVariables().Build());
        var service = new VrMergeService(
            new FfmpegClient(resolver, metrics, NullLogger<FfmpegClient>.Instance),
            new LibraryStagingJournal(journalFolder, NullLogger<LibraryStagingJournal>.Instance, TimeProvider.System));
        var parts = VrPartDetector.DetectParts([.. Directory.GetFiles(folder).Select(p => new VrFileEntry(p, Path.GetFileName(p), new FileInfo(p).Length))]);
        var candidate = await service.ProbeAsync(folder, "TEST-001", parts);
        var result = await service.MergeAsync(new VrMergeRequest { FolderPath = folder, CodeBase = "TEST-001", OrderedParts = candidate.Parts }, null);
        return (candidate, result);
    }

    private List<string> Snapshot() =>
        [.. Directory.GetFiles(folder).Order().Select(f => $"{Path.GetFileName(f)} {Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(f)))}")];

    /// <summary>A test pattern with a tone. An MP4 gets its index first, as releases do: cut in half it still opens.</summary>
    private Task CreatePartAsync(string name, string encoder, int videoSeconds, int audioSeconds)
    {
        string[] indexFirst = name.EndsWith(".mp4", StringComparison.Ordinal) ? ["-movflags", "+faststart"] : [];
        string[] quiet = encoder == "libx265" ? ["-x265-params", "log-level=error:pools=2"] : [];
        return RunFfmpegAsync(["-f", "lavfi", "-i", $"testsrc2=s=160x90:r=30000/1001:d={videoSeconds}", "-f", "lavfi", "-i", $"sine=440:d={audioSeconds}",
            "-c:v", encoder, "-preset", "ultrafast", "-bf", "3", "-threads", "2", .. quiet, "-c:a", "aac", .. indexFirst, Path.Combine(folder, name)]);
    }

    private static async Task RunFfmpegAsync(params string[] arguments)
    {
        using var process = Process.Start(new ProcessStartInfo("ffmpeg", ["-v", "error", "-nostdin", "-y", .. arguments]) { RedirectStandardError = true })!;
        var stderr = await process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        Assert.True(process.ExitCode == 0, $"ffmpeg failed: {stderr}");
    }
}
