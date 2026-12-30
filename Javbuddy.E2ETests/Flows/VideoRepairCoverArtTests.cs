using System.Buffers.Binary;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Javbuddy.Services.Ffmpeg;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.Metrics;
using Javbuddy.Services.VideoRepair;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace Javbuddy.E2ETests.Flows;

/// <summary>The B-frame repair run with the real ffmpeg on a generated video with embedded cover art (#316), and the cut
/// behind Remove scenes (#676). No browser: it is here because CI installs ffmpeg for this project only. The fixtures need an ffmpeg with libx264 on the PATH;
/// <c>Ffmpeg__Path</c>/<c>Ffmpeg__ProbePath</c> make the repair itself use another build, such as the Docker image's.</summary>
public sealed class VideoRepairCoverArtTests : IDisposable
{
    private readonly string folder = Directory.CreateTempSubdirectory("javbuddy-repair-cover-").FullName;
    private readonly string journalFolder = Directory.CreateTempSubdirectory("javbuddy-repair-journal-").FullName;
    private readonly JavbuddyMetrics metrics = new(TimeProvider.System);

    public void Dispose()
    {
        metrics.Dispose();
        Directory.Delete(folder, recursive: true);
        Directory.Delete(journalFolder, recursive: true);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Repair_FixesTheTimestamps_AndKeepsCoversAudioSubtitlesChaptersAndTags(bool coversBeforeTheVideo)
    {
        var good = await CreateBrokenVideoAsync("movie.mp4");
        var movie = PathOf("movie.mp4");
        if (coversBeforeTheVideo) MoveCoversFirst(movie);
        var before = await ProbeAsync(movie);
        Assert.Equal(coversBeforeTheVideo ? "png" : "h264", before.Streams[0].Codec);
        Assert.All(before.Streams.Single(s => s.Codec == "h264").Packets, p => Assert.Equal(p.Dts, p.Pts)); // the broken B-frames

        // What Repair Video and Remove scenes tell such a file by.
        Assert.True(await IsBrokenAsync(movie));
        Assert.False(await IsBrokenAsync(good));

        var result = await RepairAsync(movie);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.False(await IsBrokenAsync(movie));
        Assert.Equal([movie], Directory.GetFiles(folder, "movie*"));
        var after = await ProbeAsync(movie);
        // Every stream (without the chapter text track, which ffmpeg writes anew) with the same data and flags; an MP4's
        // covers are always written last.
        Assert.Equal(before.Streams.OrderBy(s => s.IsCover).Select(s => s.Identity), after.Streams.Select(s => s.Identity));
        Assert.Equal(2, after.Streams.Count(s => s.IsCover));
        Assert.Equal(before.Chapters, after.Chapters);
        Assert.Equal(["One 0.000000-1.000000", "Two 1.000000-2.000000"], after.Chapters);
        Assert.Equal(before.Tags, after.Tags);
        Assert.Contains("title=Test title", after.Tags);
        // The frames are shown in the order the undamaged video has.
        var goodVideo = (await ProbeAsync(good)).Streams.Single(s => s.Codec == "h264");
        Assert.Equal(DisplayOrder(goodVideo), DisplayOrder(after.Streams.Single(s => s.Codec == "h264")));
    }

    [Theory]
    [InlineData("-bf", "0")] // no B-frames, so its times are in stored order and still right
    [InlineData("-bf", "3")]
    public async Task FrameTimesCheck_AtFiveFramesASecond_TellsABrokenVideoFromAHealthyOne(string option, string bFrames)
    {
        await RunAsync("ffmpeg", "-f", "lavfi", "-i", "testsrc2=s=160x90:r=5:d=60", "-c:v", "libx264", "-preset", "veryfast", option, bFrames, "-threads", "2", PathOf("good.mp4"));
        await RunAsync("ffmpeg", "-i", PathOf("good.mp4"), "-c", "copy", "-bsf:v", "setts=pts=DTS", PathOf("stored-order.mp4"));

        Assert.False(await IsBrokenAsync(PathOf("good.mp4")));
        Assert.Equal(bFrames != "0", await IsBrokenAsync(PathOf("stored-order.mp4")));
    }

    [Fact]
    public async Task Repair_OfAMatroskaFileWithACover_LeavesItUnchanged()
    {
        // ffmpeg would turn the cover attachment into a one-frame video track.
        await CreateBrokenVideoAsync("source.mp4");
        var movie = PathOf("movie.mkv");
        await RunAsync("ffmpeg", "-i", PathOf("source.mp4"), "-map", "0:V", "-c", "copy",
            "-attach", PathOf("cover.png"), "-metadata:s:t:0", "mimetype=image/png", "-metadata:s:t:0", "filename=cover.png", movie);
        var original = await File.ReadAllBytesAsync(movie);

        var result = await RepairAsync(movie);

        Assert.False(result.Success);
        Assert.Contains("cover art", result.ErrorMessage);
        Assert.Equal(original, await File.ReadAllBytesAsync(movie));
        Assert.Equal([movie], Directory.GetFiles(folder, "movie*"));
    }

    [Fact]
    public async Task Cut_TakesTheMiddleOut_AndWritesTheChapters()
    {
        // 6 seconds with a keyframe every second, from which 1.6 to 4 are to go: it can stop at any frame, but only resume at a
        // keyframe.
        var movie = PathOf("movie.mp4");
        await RunAsync("ffmpeg", "-f", "lavfi", "-i", "testsrc2=s=160x90:r=25:d=6", "-f", "lavfi", "-i", "sine=440:d=6",
            "-c:v", "libx264", "-preset", "veryfast", "-bf", "0", "-g", "25", "-sc_threshold", "0", "-threads", "2", "-c:a", "aac", movie);
        var before = (await ProbeAsync(movie)).Streams.Single(s => s.Codec == "h264").Packets;
        Assert.Equal(150, before.Count);
        var client = CreateClient();
        var info = await client.ProbeAsync(movie);

        var packets = await client.ProbeVideoPacketsAsync(movie, info!, 3.5, 4.5);
        Assert.Contains(new VideoPacket(4, true), packets!);
        Assert.Contains(new VideoPacket(4.04, false), packets!);

        var frames = 0;
        var result = await VideoFileReplacer.ReplaceAsync(
            movie,
            client,
            (staging, original) => client.CutAsync(
                new FfmpegCutRequest(movie, original, [(0, 1.6), (4, 1_000_000)],
                    ";FFMETADATA1\n[CHAPTER]\nTIMEBASE=1/1000\nSTART=0\nEND=1600\ntitle=One\n[CHAPTER]\nTIMEBASE=1/1000\nSTART=1600\nEND=3600\ntitle=Two\n", staging),
                null),
            probe => probe.ChapterCount == 2 ? null : $"{probe.ChapterCount} chapters",
            NullLogger.Instance,
            new LibraryStagingJournal(journalFolder, NullLogger<LibraryStagingJournal>.Instance, TimeProvider.System),
            CancellationToken.None,
            new IntendedChange(3.6, async (staging, _) =>
            {
                // Around the cut every frame can be decoded, without a gap.
                var times = await client.DecodeFrameTimesAsync(staging, 1, 2);
                frames = times!.Count;
                Assert.All(times.Zip(times.Skip(1)), t => Assert.InRange(t.Second - t.First, 0.03, 0.05));
                return null;
            }, FileStamp.Of(movie)!.Value));

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(25, frames);
        Assert.Equal([movie], Directory.GetFiles(folder));
        var after = await ProbeAsync(movie);
        Assert.Equal(["One 0.000000-1.600000", "Two 1.600000-3.600000"], after.Chapters);
        // The same frames, bit for bit, without the 2.4 seconds in between.
        Assert.Equal(before.Where((_, frame) => frame is < 40 or >= 100).Select(p => p.Hash), after.Streams.Single(s => s.Codec == "h264").Packets.Select(p => p.Hash));
        Assert.Contains(after.Streams, s => s.Codec == "aac" && s.Packets.Count > 0);
    }

    private async Task<bool?> IsBrokenAsync(string path)
    {
        var client = CreateClient();
        return await FrameTimesCheck.IsBrokenAsync(client, path, (await client.ProbeAsync(path))!, CancellationToken.None);
    }

    private FfmpegClient CreateClient() =>
        new(new FfmpegBinaryResolver(new ConfigurationBuilder().AddEnvironmentVariables().Build()), metrics, NullLogger<FfmpegClient>.Instance);

    /// <summary>The same calls as VideoRepairService.RepairFileAsync, without a database around them.</summary>
    private Task<VideoRepairResult> RepairAsync(string path)
    {
        var client = CreateClient();
        return VideoFileReplacer.ReplaceAsync(
            path,
            client,
            (staging, info) => client.RemuxDts2PtsAsync(path, info, staging, TimeSpan.FromSeconds(2), null),
            _ => null,
            NullLogger.Instance,
            new LibraryStagingJournal(journalFolder, NullLogger<LibraryStagingJournal>.Instance, TimeProvider.System),
            CancellationToken.None);
    }

    /// <summary>Writes a 2-second test pattern whose B-frames lost their display times (PTS = DTS), with two audio tracks, a
    /// subtitle, two chapters, tags, and a PNG and a JPEG cover. Returns the undamaged video's path.</summary>
    private async Task<string> CreateBrokenVideoAsync(string name)
    {
        var good = PathOf("good.mp4");
        await File.WriteAllTextAsync(PathOf("subtitle.srt"), "1\n00:00:00,500 --> 00:00:01,500\nHello\n");
        await File.WriteAllTextAsync(PathOf("metadata.txt"),
            ";FFMETADATA1\ntitle=Test title\nartist=Test artist\n[CHAPTER]\nTIMEBASE=1/1000\nSTART=0\nEND=1000\ntitle=One\n[CHAPTER]\nTIMEBASE=1/1000\nSTART=1000\nEND=2000\ntitle=Two\n");
        await RunAsync("ffmpeg", "-f", "lavfi", "-i", "testsrc2=s=160x90:r=25:d=2", "-f", "lavfi", "-i", "sine=440:d=2",
            "-c:v", "libx264", "-preset", "veryfast", "-bf", "3", "-threads", "2", "-c:a", "aac", good);
        await RunAsync("ffmpeg", "-f", "lavfi", "-i", "testsrc=s=64x96", "-frames:v", "1", PathOf("cover.png"));
        await RunAsync("ffmpeg", "-f", "lavfi", "-i", "testsrc=s=96x64", "-frames:v", "1", PathOf("cover.jpg"));
        await RunAsync("ffmpeg", "-i", good, "-map", "0:v", "-c", "copy", "-bsf:v", "setts=pts=DTS", PathOf("broken.mp4"));
        await RunAsync("ffmpeg", "-i", PathOf("broken.mp4"), "-i", good, "-i", PathOf("subtitle.srt"), "-i", PathOf("cover.png"), "-i", PathOf("cover.jpg"), "-i", PathOf("metadata.txt"),
            "-map", "0:v", "-map", "1:a", "-map", "1:a", "-map", "2", "-map", "3", "-map", "4", "-map_metadata", "5", "-map_chapters", "5",
            "-c", "copy", "-c:s", "mov_text", "-metadata:s:a:0", "language=jpn", "-metadata:s:a:1", "language=eng",
            "-disposition:v:1", "attached_pic", "-disposition:v:2", "attached_pic", PathOf(name));
        return good;
    }

    /// <summary>Moves the MP4's udta box (tags and covers) before its tracks, so ffmpeg numbers the covers first, as in files
    /// from some other tools. The box sizes don't change and moov comes after the media data, so no offset does either.</summary>
    private static void MoveCoversFirst(string path)
    {
        var file = File.ReadAllBytes(path);
        var moov = Boxes(file, 0, file.Length).Single(b => b.Type == "moov");
        Assert.Equal(file.Length, moov.Start + moov.Length);
        var children = Boxes(file, moov.Start + 8, file.Length).OrderBy(b => b.Type switch { "mvhd" => 0, "udta" => 1, _ => 2 }).ToList();
        byte[] reordered = [.. file[..(moov.Start + 8)], .. children.SelectMany(b => file[b.Start..(b.Start + b.Length)])];
        Assert.Equal(file.Length, reordered.Length);
        File.WriteAllBytes(path, reordered);
    }

    private static List<(string Type, int Start, int Length)> Boxes(byte[] file, int start, int end)
    {
        var boxes = new List<(string, int, int)>();
        while (start < end)
        {
            var length = (int)BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(start));
            boxes.Add((Encoding.ASCII.GetString(file, start + 4, 4), start, length));
            start += length;
        }
        return boxes;
    }

    /// <summary>The frames in the order they are shown. Without the last ones: dts2pts puts up to two frames at the very end
    /// of a file in the wrong place, with or without a cover.</summary>
    private static List<string> DisplayOrder(ProbedStream video) => [.. video.Packets.Take(40).OrderBy(p => p.Pts).Select(p => p.Hash)];

    private sealed record Packet(long Pts, long Dts, int Size, string Hash);

    private sealed record ProbedStream(string Codec, bool IsCover, string Language, List<Packet> Packets)
    {
        public string Identity => $"{Codec} cover={IsCover} {Language} {string.Join(',', Packets.Select(p => p.Hash))}";
    }

    private sealed record ProbedFile(List<ProbedStream> Streams, List<string> Chapters, List<string> Tags);

    private static async Task<ProbedFile> ProbeAsync(string path)
    {
        using var json = JsonDocument.Parse(await RunAsync("ffprobe", "-of", "json", "-show_format", "-show_streams", "-show_chapters", "-show_packets", "-show_data_hash", "md5", path));
        var root = json.RootElement;
        var packets = root.GetProperty("packets").EnumerateArray().ToLookup(
            p => p.GetProperty("stream_index").GetInt32(),
            p => new Packet(Timestamp(p, "pts"), Timestamp(p, "dts"), int.Parse(p.GetProperty("size").GetString()!), p.GetProperty("data_hash").GetString()!));
        var streams = root.GetProperty("streams").EnumerateArray()
            .Where(s => s.GetProperty("codec_type").GetString() != "data")
            .Select(s => new ProbedStream(
                s.GetProperty("codec_name").GetString()!,
                s.GetProperty("disposition").GetProperty("attached_pic").GetInt32() == 1,
                s.TryGetProperty("tags", out var tags) && tags.TryGetProperty("language", out var language) ? language.GetString()! : "",
                // A 2-byte mov_text sample is a gap between subtitles; ffmpeg may add one.
                [.. packets[s.GetProperty("index").GetInt32()].Where(p => p.Size > 2)]))
            .ToList();
        var chapters = root.GetProperty("chapters").EnumerateArray()
            .Select(c => $"{c.GetProperty("tags").GetProperty("title").GetString()} {c.GetProperty("start_time").GetString()}-{c.GetProperty("end_time").GetString()}")
            .ToList();
        var formatTags = root.GetProperty("format").GetProperty("tags").EnumerateObject()
            .Where(t => t.Name != "encoder") // names the ffmpeg build that wrote the file
            .Select(t => $"{t.Name}={t.Value.GetString()}")
            .ToList();
        return new ProbedFile(streams, chapters, formatTags);
    }

    // A cover's packet has no timestamps.
    private static long Timestamp(JsonElement packet, string name) => packet.TryGetProperty(name, out var value) ? value.GetInt64() : 0;

    private string PathOf(string name) => Path.Combine(folder, name);

    private static async Task<string> RunAsync(string tool, params string[] arguments)
    {
        string[] common = tool == "ffmpeg" ? ["-v", "error", "-nostdin", "-y"] : ["-v", "error"];
        using var process = Process.Start(new ProcessStartInfo(tool, [.. common, .. arguments])
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        })!;
        var stderr = process.StandardError.ReadToEndAsync();
        var stdout = await process.StandardOutput.ReadToEndAsync();
        await process.WaitForExitAsync();
        Assert.True(process.ExitCode == 0, $"{tool} failed: {await stderr}");
        return stdout;
    }
}
