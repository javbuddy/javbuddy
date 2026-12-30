using Javbuddy.Services.Ffmpeg;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.Movies;
using Javbuddy.Tests.TestSupport;
using NSubstitute;

namespace Javbuddy.Tests.Services.Ffmpeg;

public class FfmpegClientTests
{
    [Fact]
    public void ParseProgressLine_RealStderrLine_ComputesPercentAgainstTotalDuration()
    {
        var line = "frame=15411 fps=2758 q=-1.0 size=  306432kB time=00:04:17.42 bitrate=9751.4kbits/s speed=46.1x";
        var totalDuration = TimeSpan.FromMinutes(80.933333); // ~4856.43s, the devr-041 combined duration

        var progress = FfmpegClient.ParseProgressLine(line, totalDuration);

        Assert.NotNull(progress);
        Assert.Equal(new TimeSpan(0, 0, 4, 17, 420), progress.Elapsed);
        Assert.InRange(progress.PercentComplete, 5.29, 5.31);
    }

    [Fact]
    public void ParseProgressLine_NoTimeField_ReturnsNull()
    {
        var line = "Stream mapping:\n  Stream #0:0 -> #0:0 (copy)";

        var progress = FfmpegClient.ParseProgressLine(line, TimeSpan.FromMinutes(10));

        Assert.Null(progress);
    }

    [Fact]
    public void ParseProgressLine_ZeroTotalDuration_ReturnsZeroPercentInsteadOfDividingByZero()
    {
        var line = "frame=1 time=00:00:01.00 bitrate=100kbits/s";

        var progress = FfmpegClient.ParseProgressLine(line, TimeSpan.Zero);

        Assert.NotNull(progress);
        Assert.Equal(0, progress.PercentComplete);
    }

    [Fact]
    public void ParseProgressLine_ElapsedPastTotalDuration_ClampsPercentTo100()
    {
        var line = "frame=1 time=00:10:00.00 bitrate=100kbits/s";

        var progress = FfmpegClient.ParseProgressLine(line, TimeSpan.FromMinutes(5));

        Assert.Equal(100, progress!.PercentComplete);
    }

    [Fact]
    public void BuildPacketTimesArguments_ReadsOneWindowBeforeEachPosition()
    {
        var arguments = FfmpegClient.BuildPacketTimesArguments("/v/a.mp4", [0.5, 2400.0215], 1);

        Assert.Equal("0%0.5,2399.022%2400.022", arguments[arguments.IndexOf("-read_intervals") + 1]);
        Assert.Equal("/v/a.mp4", arguments[^1]);
    }

    [Fact]
    public void ParsePacketTimes_KeepsVideoAndAudioPacketsWithATime()
    {
        var times = FfmpegClient.ParsePacketTimes("""
            {"packets": [
                {"codec_type": "video", "pts_time": "1.500000"},
                {"codec_type": "audio", "pts_time": "1.520000"},
                {"codec_type": "data", "pts_time": "9.000000"},
                {"codec_type": "video"}
            ]}
            """);

        Assert.Equal([1.5, 1.52], times);
        Assert.Empty(FfmpegClient.ParsePacketTimes("{}")!);
        Assert.Null(FfmpegClient.ParsePacketTimes("not json"));
    }

    [Theory]
    // MKV: only a DURATION tag, holding the end timestamp. A subtitle and a cover don't count, a start offset is taken off.
    [InlineData("""{"format": {"start_time": "0.0", "duration": "14.0"}, "streams": [{"codec_type": "video", "tags": {"DURATION": "00:00:08.023000000"}}, {"codec_type": "subtitle", "duration": "14.0"}, {"codec_type": "video", "duration": "14.0", "disposition": {"attached_pic": 1}}]}""", 8.023)]
    [InlineData("""{"format": {"start_time": "5.0", "duration": "3725.5"}, "streams": [{"codec_type": "video", "tags": {"DURATION": "01:02:05.500000000"}}]}""", 3720.5)]
    [InlineData("""{"format": {"start_time": "5.0", "duration": "8.0"}, "streams": [{"codec_type": "video", "start_time": "5.0", "duration": "8.0"}, {"codec_type": "audio", "start_time": "5.0", "duration": "3.0"}]}""", 8.0)]
    [InlineData("""{"format": {"duration": "8.0"}, "streams": [{"codec_type": "video"}, {"codec_type": "audio", "duration": "3.0"}]}""", null)]
    public void ParseProbeOutput_ReadsWhereVideoAndAudioEnd(string json, double? expected)
    {
        var actual = FfmpegClient.ParseProbeOutput(json)!.MediaSeconds;

        Assert.Equal(expected is null, actual is null);
        if (expected is { } seconds) Assert.Equal(seconds, actual!.Value, 3);
    }

    [Fact]
    public void ParseProbeOutput_MapsChaptersWithTitles()
    {
        // Shape as printed by ffprobe (checked against a real run) for a file muxed from an FFMETADATA chapter file (the VR
        // merge's output), plus a second file's uppercase TITLE and an untitled chapter.
        const string json = """
            {
                "chapters": [
                    { "id": 0, "time_base": "1/1000", "start": 0, "start_time": "0.000000", "end": 4000, "end_time": "4.000000", "tags": { "title": "DEVR-041-A" } },
                    { "id": 1, "time_base": "1/1000", "start": 4000, "start_time": "4.000000", "end": 7500, "end_time": "7.500000", "tags": { "TITLE": " Part B " } },
                    { "id": 2, "time_base": "1/1000", "start": 7500, "start_time": "7.500000", "end": 10000, "end_time": "10.000000" }
                ],
                "format": { "duration": "10.000000" }
            }
            """;

        var info = FfmpegClient.ParseProbeOutput(json);

        Assert.NotNull(info);
        Assert.Equal(3, info.ChapterCount);
        Assert.Equal(
            [new FfprobeChapterInfo(0, 4, "DEVR-041-A"), new FfprobeChapterInfo(4, 7.5, "Part B"), new FfprobeChapterInfo(7.5, 10, null)],
            info.Chapters);
        Assert.Equal(10, info.DurationSeconds);
    }

    [Fact]
    public void ParseProbeOutput_SkipsEmbeddedCoverArt_ForTheVideoStream()
    {
        // An MP4 whose embedded poster (mjpeg, attached_pic) comes before the real H.264 stream.
        const string json = """
            {
                "streams": [
                    { "index": 0, "codec_name": "mjpeg", "codec_type": "video", "width": 800, "height": 538, "disposition": { "default": 0, "attached_pic": 1 } },
                    { "index": 1, "codec_name": "h264", "codec_type": "video", "width": 1920, "height": 1080, "r_frame_rate": "30000/1001", "disposition": { "default": 1, "attached_pic": 0 } },
                    { "index": 2, "codec_name": "aac", "codec_type": "audio", "channels": 2, "disposition": { "default": 1, "attached_pic": 0 } }
                ],
                "format": { "duration": "10.000000" }
            }
            """;

        var info = FfmpegClient.ParseProbeOutput(json)!;

        Assert.Equal("h264", info.VideoCodec);
        Assert.Equal(1920, info.Width);
        Assert.Equal("aac", info.AudioCodec);
        Assert.Equal(2, info.VideoStreamCount);
        Assert.Equal([0], info.CoverStreamPositions);
        Assert.Equal(1, info.AudioStreamCount);
        Assert.Equal(0, info.SubtitleStreamCount);
    }

    [Fact]
    public void ParseProbeOutput_CountsStreamsByType()
    {
        // codec_type values as ffprobe prints them for an MKV with two audio tracks and an SRT subtitle (checked against a real run).
        const string json = """
            {
                "streams": [
                    { "index": 0, "codec_name": "h264", "codec_type": "video" },
                    { "index": 1, "codec_name": "aac", "codec_type": "audio" },
                    { "index": 2, "codec_name": "aac", "codec_type": "audio" },
                    { "index": 3, "codec_name": "subrip", "codec_type": "subtitle" },
                    { "index": 4, "codec_type": "attachment" }
                ],
                "format": { "duration": "3.023000" }
            }
            """;

        var info = FfmpegClient.ParseProbeOutput(json)!;

        Assert.Equal(1, info.VideoStreamCount);
        Assert.Equal(2, info.AudioStreamCount);
        Assert.Equal(1, info.SubtitleStreamCount);
    }

    [Fact]
    public void ParseProbeOutput_NoChaptersOrInvalidJson()
    {
        Assert.Empty(FfmpegClient.ParseProbeOutput("""{ "format": { "duration": "5" } }""")!.Chapters);
        Assert.Null(FfmpegClient.ParseProbeOutput("not json"));
    }

    [Fact]
    public void StillArguments_SeekBeforeInput_ScaleTo360pAsBt601_LibWebpQ85()
    {
        Assert.Equal(
            ["-hide_banner", "-nostdin", "-y", "-ss", "603.5", "-i", "in.mp4", "-frames:v", "1", "-an",
             "-vf", "scale=-2:360:flags=lanczos+accurate_rnd+full_chroma_int:out_color_matrix=bt601:out_range=tv",
             "-c:v", "libwebp", "-quality", "85", "-compression_level", "6", "out.webp"],
            FfmpegClient.BuildStillArguments("in.mp4", 603.5, EyeCrop.None, "out.webp"));
    }

    [Fact]
    public void FrameArguments_CropToTheLeftEye_WhenAsked()
    {
        var args = FfmpegClient.BuildFrameWebpArguments("in.mp4", 1, true, "out.webp");

        Assert.Equal("crop=iw/2:ih:0:0,scale=iw:ih:flags=lanczos+accurate_rnd+full_chroma_int:out_color_matrix=bt601:out_range=tv", args[args.IndexOf("-vf") + 1]);
    }

    [Fact]
    public void FrameArguments_UseOnlyEncodersTheBundledFfmpegHas_FullSizeWebpAsBt601()
    {
        // The Docker image's ffmpeg is built with --enable-encoder=libwebp,libsvtav1,wrapped_avframe,pcm_s16le only,
        // so a frame must not ask for mjpeg (an ".jpg" output would) or any other encoder.
        var args = FfmpegClient.BuildFrameWebpArguments("in.mp4", 603.5, false, "out.webp");

        Assert.Equal(
            ["-hide_banner", "-nostdin", "-y", "-ss", "603.5", "-i", "in.mp4", "-frames:v", "1", "-an", "-sn",
             "-vf", "scale=iw:ih:flags=lanczos+accurate_rnd+full_chroma_int:out_color_matrix=bt601:out_range=tv",
             "-c:v", "libwebp", "-quality", "95", "-compression_level", "4", "out.webp"],
            args);
    }

    [Fact]
    public void PreviewVideoArguments_CropLeftEye_SourceFrameRateUpTo60_Av1Crf34_TaggedBt709()
    {
        Assert.Equal(
            ["-hide_banner", "-nostdin", "-y", "-ss", "603", "-t", "4", "-i", "in.mp4", "-an", "-sn", "-dn",
             "-vf", "crop=iw/2:ih:0:0,scale=-2:360:flags=lanczos+accurate_rnd+full_chroma_int:out_color_matrix=bt709:out_range=tv,"
                 + "setparams=colorspace=bt709:color_primaries=bt709:color_trc=bt709:range=tv",
             "-fpsmax", "60",
             "-c:v", "libsvtav1", "-crf", "34", "-preset", "6",
             "-pix_fmt", "yuv420p", "-f", "webm", "out.webm"],
            FfmpegClient.BuildPreviewVideoArguments("in.mp4", 603, 4, EyeCrop.Left, "out.webm"));
    }

    [Theory]
    [InlineData(EyeCrop.None, "scale=-2:360:", false)]
    [InlineData(EyeCrop.Left, "crop=iw/2:ih:0:0,scale=-2:360:", false)]
    [InlineData(EyeCrop.Top, "crop=iw:ih/2:0:0,scale=-2:360:", false)]
    [InlineData(EyeCrop.LeftHalfWidth, "crop=iw/2:ih:0:0,scale=trunc(360*iw/ih)*2:360:", true)]
    [InlineData(EyeCrop.TopHalfHeight, "crop=iw:ih/2:0:0,scale=trunc(90*iw/ih)*2:360:", true)]
    public void SceneMedia_CropsToOneEye_AndGivesAHalfSizeOneItsShapeBack(EyeCrop crop, string start, bool squarePixels)
    {
        foreach (var arguments in new[] { FfmpegClient.BuildStillArguments("in.mp4", 1, crop, "out.webp"), FfmpegClient.BuildPreviewVideoArguments("in.mp4", 1, 4, crop, "out.webm") })
        {
            var filter = arguments[arguments.IndexOf("-vf") + 1];
            Assert.StartsWith(start, filter);
            Assert.Equal(squarePixels, filter.Contains("setsar=1"));
        }
    }

    [Fact]
    public void ClipCopyArguments_SeekOnInput_StreamCopyVideoAndAudio_IntoTheGivenMuxer()
    {
        Assert.Equal(
            ["-hide_banner", "-nostdin", "-y", "-ss", "17.5", "-i", "in.mkv", "-t", "10",
             "-map", "0:V", "-map", "0:a?", "-c", "copy", "-avoid_negative_ts", "make_zero", "-f", "mp4", "out.clip"],
            FfmpegClient.BuildClipCopyArguments("in.mkv", 17.5, 10, "mp4", "out.clip"));
    }

    [Fact]
    public void ChapterRemuxArguments_ReplaceChapters_DropOldChapterTrack_KeepTags()
    {
        Assert.Equal(
            ["-hide_banner", "-nostdin", "-y", "-i", "in.mp4", "-i", "meta.txt", "-map", "0", "-map", "-0:d?",
             "-map_metadata", "0", "-map_chapters", "1", "-c", "copy", "-movflags", "+faststart", "-strict", "unofficial", "out.mp4"],
            FfmpegClient.BuildChapterRemuxArguments("in.mp4", "meta.txt", "out.mp4"));
        Assert.DoesNotContain("-movflags", FfmpegClient.BuildChapterRemuxArguments("in.mkv", "meta.txt", "out.mkv"));
    }

    [Fact]
    public void Dts2PtsRemuxArguments_KeepAllStreamsButData_FaststartOnlyForMp4Family()
    {
        var oneVideo = new FfprobeMediaInfo { VideoStreamCount = 1 };

        // -map -0:d?: MP4 files can carry RTP hint tracks (codec "unknown" data streams), which the
        // MP4 muxer can't write, failing the whole repair with exit 234.
        Assert.Equal(
            ["-hide_banner", "-nostdin", "-y", "-fflags", "+genpts", "-i", "in.mp4", "-map", "0", "-map", "-0:d?",
             "-c", "copy", "-bsf:v:0", "dts2pts", "-avoid_negative_ts", "make_zero", "-movflags", "+faststart", "-strict", "unofficial", "out.mp4"],
            FfmpegClient.BuildDts2PtsRemuxArguments("in.mp4", oneVideo, "out.mp4"));
        Assert.DoesNotContain("-movflags", FfmpegClient.BuildDts2PtsRemuxArguments("in.mkv", oneVideo, "out.mkv"));
    }

    [Theory]
    [InlineData(2, new[] { 1 }, new[] { "-bsf:v:0" })]
    [InlineData(3, new[] { 0, 1 }, new[] { "-bsf:v:2" })]
    [InlineData(4, new[] { 1, 3 }, new[] { "-bsf:v:0", "-bsf:v:2" })]
    public void Dts2PtsRemuxArguments_FilterOnlyTheRealVideoStreams(int videoStreams, int[] covers, string[] expected)
    {
        var info = new FfprobeMediaInfo { VideoStreamCount = videoStreams, CoverStreamPositions = covers };

        Assert.Equal(expected, FfmpegClient.BuildDts2PtsRemuxArguments("in.mp4", info, "out.mp4").Where(a => a.StartsWith("-bsf", StringComparison.Ordinal)));
    }

    [Fact]
    public void ConcatArguments_MapTheGivenStreamsByPosition()
    {
        Assert.Equal(
            ["-hide_banner", "-nostdin", "-y", "-fflags", "+genpts", "-f", "concat", "-safe", "0", "-i", "list.txt", "-i", "meta.txt",
             "-map", "0:0", "-map", "0:2", "-map", "0:3", "-c", "copy", "-map_metadata", "1", "-avoid_negative_ts", "make_zero",
             "-strict", "unofficial", "out.mp4"],
            FfmpegClient.BuildConcatArguments("list.txt", "meta.txt", [0, 2, 3], "out.mp4"));
    }

    [Theory]
    [InlineData("out.mp4", new[] { "-strict", "unofficial", "out.mp4" })]
    [InlineData("out.mkv", new[] { "-strict", "unofficial", "out.mkv" })]
    [InlineData("out.M4V", new[] { "-strict", "unofficial", "-f", "mp4", "out.M4V" })] // not ffmpeg's iPod muxer
    public void EveryRewrite_EndsWithTheOptionsThatKeepVrAndDolbyVisionData(string output, string[] expected)
    {
        var info = new FfprobeMediaInfo { VideoStreamCount = 1 };

        List<string>[] rewrites =
        [
            FfmpegClient.BuildDts2PtsRemuxArguments("in", info, output),
            FfmpegClient.BuildChapterRemuxArguments("in", "meta.txt", output),
            FfmpegClient.BuildCutArguments(new FfmpegCutRequest("in", info, [(0, 100)], null, output), null),
            FfmpegClient.BuildConcatArguments("list.txt", "meta.txt", [0], output),
        ];

        Assert.All(rewrites, arguments => Assert.Equal(expected, arguments.TakeLast(expected.Length)));
    }

    [Fact]
    public void ParseProbeOutput_ReadsSideDataAndMediaStreams_WithoutCoversAndData()
    {
        // Shortened from ffprobe 9.1's output for a side-by-side MP4 with a cover first.
        var info = FfmpegClient.ParseProbeOutput("""
            {"streams":[
              {"index":0,"codec_name":"png","codec_type":"video","disposition":{"attached_pic":1},"side_data_list":[{"side_data_type":"Display Matrix","rotation":90}]},
              {"index":1,"codec_name":"hevc","codec_type":"video","disposition":{"attached_pic":0},"side_data_list":[
                {"side_data_type":"CPB properties","max_bitrate":0},
                {"side_data_type":"Stereo 3D","type":"side by side","inverted":0},
                {"side_data_type":"Spherical Mapping","projection":"tiled equirectangular","bound_left":321},
                {"side_data_type":"DOVI configuration record","dv_profile":8},
                {"side_data_type":"Something new","type":7,"projection":[1]}]},
              {"index":2,"codec_name":"aac","codec_type":"audio"},
              {"index":3,"codec_name":"bin_data","codec_type":"data"},
              {"index":4,"codec_name":"mov_text","codec_type":"subtitle"}]}
            """)!;

        Assert.Equal(
            ["Stereo 3D (side by side)", "Spherical Mapping (tiled equirectangular)", "DOVI configuration record", "Something new"],
            info.VideoSideData.Select(d => d.Description));
        Assert.All(info.VideoSideData, d => Assert.Equal(0, d.Track));
        Assert.Equal([new(1, "video", "hevc"), new(2, "audio", "aac"), new(4, "subtitle", "mov_text")], info.MediaStreams);
    }

    [Fact]
    public async Task RemuxDts2PtsAsync_WithOnlyACover_FailsWithoutRunning()
    {
        var resolver = Substitute.For<IFfmpegBinaryResolver>();
        resolver.FfmpegPath.Returns("/nonexistent/ffmpeg"); // starting it would throw
        var client = TestServices.FfmpegClient(resolver);
        var info = new FfprobeMediaInfo { VideoStreamCount = 1, CoverStreamPositions = [0] };

        var result = await client.RemuxDts2PtsAsync("in.mp4", info, "out.mp4", TimeSpan.FromMinutes(1), null);

        Assert.False(result.Success);
        Assert.Contains("no video stream", result.ErrorMessage);
    }

    [Fact]
    public void ParseSceneSignalLine_ReadsBlackdetectAndScdetReports()
    {
        // Lines as printed by ffmpeg 8.1.2.
        Assert.Equal(
            new FfmpegBlackStretch(0, 9.910178),
            FfmpegClient.ParseSceneSignalLine("[Parsed_blackdetect_1 @ 0x7f058000fa40] black_start:0 black_end:9.910178 black_duration:9.910178"));
        Assert.Equal(
            new FfmpegSceneCut(33.6336, 24.126),
            FfmpegClient.ParseSceneSignalLine("[Parsed_scdet_2 @ 0x7f085c00fcc0] lavfi.scd.score: 24.126, lavfi.scd.time: 33.6336"));
        Assert.Null(FfmpegClient.ParseSceneSignalLine("frame= 1016 fps=120 q=-0.0 size=N/A time=00:00:33.90 bitrate=N/A speed=3.99x"));
    }

    [Fact]
    public void SceneDetectionArguments_VideoOnly_Downscaled_BothFilters()
    {
        Assert.Equal(
            ["-hide_banner", "-nostdin", "-i", "in.mkv", "-an", "-sn", "-dn",
             "-vf", "scale=480:-2,blackdetect=d=0.3:pix_th=0.10,scdet=threshold=8", "-f", "null", "-"],
            FfmpegClient.BuildSceneDetectionArguments("in.mkv"));
    }

    [Fact]
    public async Task RemuxDts2PtsAsync_WhenFfmpegNotAvailable_ReturnsFailed()
    {
        var binaryResolver = Substitute.For<IFfmpegBinaryResolver>();
        binaryResolver.FfmpegPath.Returns((string?)null);
        var client = TestServices.FfmpegClient(binaryResolver);

        var result = await client.RemuxDts2PtsAsync("input.mp4", new FfprobeMediaInfo { VideoStreamCount = 1 }, "output.mp4", TimeSpan.FromMinutes(1), null);

        Assert.False(result.Success);
        Assert.Contains("ffmpeg is not available", result.ErrorMessage);
    }

    [Fact]
    public async Task ConcatWithChaptersAsync_WhenFfmpegNotAvailable_SaysHowToProvideIt()
    {
        var binaryResolver = Substitute.For<IFfmpegBinaryResolver>();
        binaryResolver.FfmpegPath.Returns((string?)null);

        var result = await TestServices.FfmpegClient(binaryResolver).ConcatWithChaptersAsync(new FfmpegConcatRequest([], [], "output.mp4"), progress: null);

        Assert.False(result.Success);
        Assert.Contains("Ffmpeg__Path", result.ErrorMessage);
        Assert.DoesNotContain("Path Mappings", result.ErrorMessage);
    }

    [Fact]
    public void BuildTrickplayArguments_DecodesTheWholeVideo_IntoTiledWebpSheets()
    {
        var request = new FfmpegTrickplayRequest(10, 320, 180, 10, 10, EyeCrop.None, KeyframeOnly: false);

        Assert.Equal(
            ["-hide_banner", "-nostdin", "-y", "-i", "in.mp4", "-an", "-sn", "-dn",
             "-vf", "fps=1/10,scale=320:180:flags=lanczos+accurate_rnd+full_chroma_int:out_color_matrix=bt601:out_range=tv,showinfo,tile=10x10", "-c:v", "libwebp", "-quality", "75",
             "-start_number", "0", Path.Combine("out", "%d.webp")],
            FfmpegClient.BuildTrickplayArguments("in.mp4", request, "out"));
    }

    [Fact]
    public void BuildTrickplayArguments_KeyframeOnlyAndVr_SkipNonKeyframes_AndCropToTheLeftEye()
    {
        var request = new FfmpegTrickplayRequest(10, 320, 320, 10, 10, EyeCrop.Left, KeyframeOnly: true);

        var arguments = FfmpegClient.BuildTrickplayArguments("in.mp4", request, "out");

        Assert.Equal(["-skip_frame", "nokey", "-i", "in.mp4"], arguments[3..7]);
        Assert.Equal("crop=iw/2:ih:0:0,fps=1/10,scale=320:320:flags=lanczos+accurate_rnd+full_chroma_int:out_color_matrix=bt601:out_range=tv,showinfo,tile=10x10", arguments[arguments.IndexOf("-vf") + 1]);
    }

    [Fact]
    public void BuildTrickplayArguments_Clip_SeeksToItsStart_AndStopsAfterItsLength()
    {
        var request = new FfmpegTrickplayRequest(1, 320, 180, 10, 10, EyeCrop.None, KeyframeOnly: false, StartSeconds: 125.5, LengthSeconds: 30);

        var arguments = FfmpegClient.BuildTrickplayArguments("in.mp4", request, "out");

        Assert.Equal(["-ss", "125.5", "-t", "30", "-i", "in.mp4"], arguments[3..9]);
        Assert.StartsWith("fps=1/1,", arguments[arguments.IndexOf("-vf") + 1]);
    }

    [Fact]
    public void ParseShowinfoLine_RealStderrLine_ComputesPercentAgainstTotalDuration()
    {
        // Captured from ffmpeg 8.1 generating trickplay for a real 1080p file.
        var line = "[Parsed_showinfo_2 @ 0x7f7de800fdc0] n:  54 pts:     54 pts_time:540     duration:      1 duration_time:10      fmt:yuv420p cl:unspecified sar:1/1 s:320x180 i:P iskey:0 type:B checksum:6A6EC358";

        var progress = FfmpegClient.ParseShowinfoLine(line, TimeSpan.FromSeconds(7200));

        Assert.NotNull(progress);
        Assert.Equal(TimeSpan.FromSeconds(540), progress.Elapsed);
        Assert.Equal(7.5, progress.PercentComplete, 3);
    }

    [Theory]
    [InlineData("[Parsed_showinfo_2 @ 0x7f7de800fdc0] config in time_base: 10/1, frame_rate: 1/10")]
    [InlineData("[Parsed_showinfo_2 @ 0x7f7de800fdc0] color_range:tv color_space:bt470bg color_primaries:unknown color_trc:unknown")]
    [InlineData("frame=    1 fps=0.0 q=-0.0 Lsize=N/A time=00:16:40.00 bitrate=N/A speed=39.9x")]
    public void ParseShowinfoLine_OtherLines_ReturnNull(string line) =>
        Assert.Null(FfmpegClient.ParseShowinfoLine(line, TimeSpan.FromSeconds(7200)));

    [Fact]
    public async Task GenerateTrickplayAsync_WithoutFfmpeg_Fails()
    {
        var resolver = Substitute.For<IFfmpegBinaryResolver>();
        resolver.FfmpegPath.Returns((string?)null);

        var result = await TestServices.FfmpegClient(resolver).GenerateTrickplayAsync(
            "in.mp4", new FfmpegTrickplayRequest(10, 320, 180, 10, 10, EyeCrop.None, false), "out", TimeSpan.FromMinutes(1), progress: null);

        Assert.False(result.Success);
    }

    [Fact]
    public async Task Runs_StartAtBelowNormalPriority()
    {
        if (OperatingSystem.IsWindows()) return;
        // A stand-in ffmpeg that reports its own niceness on stderr and fails, so the value lands in
        // the error message. The sleep gives the client time to lower the priority after starting it.
        var dir = Directory.CreateTempSubdirectory("javbuddy-ffmpeg-priority-test-").FullName;
        try
        {
            var script = Path.Combine(dir, "ffmpeg");
            await File.WriteAllTextAsync(script, "#!/bin/sh\nsleep 0.5\necho \"niceness $(nice)\" >&2\nexit 1\n");
            File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            var binaryResolver = Substitute.For<IFfmpegBinaryResolver>();
            binaryResolver.FfmpegPath.Returns(script);

            var result = await TestServices.FfmpegClient(binaryResolver).ExtractStillWebpAsync("in.mp4", 0, EyeCrop.None, "out.webp");

            var niceness = int.Parse(result.ErrorMessage!.Split(' ').Last());
            Assert.True(niceness >= 10, result.ErrorMessage);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void CopyProgressParser_IsFinishingOnceTheIndexIsBeingMoved()
    {
        var parse = FfmpegClient.CopyProgressParser();
        var total = TimeSpan.FromSeconds(100);

        Assert.Equal(new FfmpegProgress(97, TimeSpan.FromSeconds(97)), parse("frame=1 time=00:01:37.00 bitrate=1", total));
        Assert.Equal(new FfmpegProgress(100, total, Finishing: true), parse("[mp4 @ 0x55] Starting second pass: moving the moov atom to the beginning of the file", total));
        Assert.Null(parse("frame=1 time=00:01:39.90 bitrate=1", total));
    }

    [Fact]
    public async Task CutAsync_ProgressCountsTheWholeInput_NotOnlyWhatIsKept()
    {
        if (OperatingSystem.IsWindows()) return;
        var dir = Directory.CreateTempSubdirectory("javbuddy-tests-").FullName;
        try
        {
            var ffmpeg = Path.Combine(dir, "ffmpeg");
            await File.WriteAllTextAsync(ffmpeg, "#!/bin/sh\necho 'frame=1 time=00:01:00.00 bitrate=1' >&2\n");
            File.SetUnixFileMode(ffmpeg, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            var binaryResolver = Substitute.For<IFfmpegBinaryResolver>();
            binaryResolver.FfmpegPath.Returns(ffmpeg);
            var reported = new List<FfmpegProgress>();
            var request = new FfmpegCutRequest("in.mp4", new FfprobeMediaInfo { DurationSeconds = 200 }, [(0, 20), (170, 1_000_000)], null, Path.Combine(dir, "out.mp4"));

            var result = await TestServices.FfmpegClient(binaryResolver).CutAsync(request, new ImmediateProgress<FfmpegProgress>(reported.Add));

            Assert.True(result.Success, result.ErrorMessage);
            Assert.Equal([(30, false), (100, true)], reported.Select(p => (p.PercentComplete, p.Finishing)));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void BuildCutArguments_DropsAndShiftsByDisplayTime_LeavingCoversAlone()
    {
        var info = new FfprobeMediaInfo { VideoStreamCount = 2, CoverStreamPositions = [0], AudioStreamCount = 1 };

        var arguments = FfmpegClient.BuildCutArguments(new FfmpegCutRequest("in.mp4", info, [(0, 100), (195.5, 1000000)], "chapters", "out.mp4"), "meta.txt");

        const string filter = "noise=amount=0:drop=not(lt(pts*tb\\,99.999500)+gte(pts*tb\\,195.499500)*lt(pts*tb\\,999999.999500)),"
            + "setts=pts=PTS-round((gte(PTS*TB\\,-0.000500)*0.000000+gte(PTS*TB\\,195.499500)*95.500000)/TB):dts=DTS-round((gte(PTS*TB\\,-0.000500)*0.000000+gte(PTS*TB\\,195.499500)*95.500000)/TB)";
        Assert.Equal(
            ["-hide_banner", "-nostdin", "-y", "-i", "in.mp4", "-i", "meta.txt", "-map", "0", "-map", "-0:d?", "-map_metadata", "0", "-map_chapters", "1", "-c", "copy",
             "-bsf:v:1", filter, "-bsf:a", filter, "-movflags", "+faststart", "-strict", "unofficial", "out.mp4"],
            arguments);
    }

    [Fact]
    public void BuildCutArguments_Matroska_ClearsTheUncutTracksStatistics()
    {
        var arguments = FfmpegClient.BuildCutArguments(new FfmpegCutRequest("in.mkv", new FfprobeMediaInfo { VideoStreamCount = 1 }, [(0, 100)], null, "out.mkv"), null);

        Assert.Contains("BPS-eng=", arguments);
        Assert.DoesNotContain("-movflags", arguments);
        Assert.Equal("-1", arguments[arguments.IndexOf("-map_chapters") + 1]);
    }

    [Fact]
    public void VideoPackets_AreReadFromTheMainVideo_AndCountedFromTheContentsStart()
    {
        var info = new FfprobeMediaInfo { VideoStreamCount = 2, CoverStreamPositions = [0], StartSeconds = 1.5 };

        Assert.Equal(
            ["-select_streams", "v:1", "-read_intervals", "11.5%15.5", "-show_entries", "packet=pts_time,flags", "in.mkv"],
            FfmpegClient.BuildVideoPacketsArguments("in.mkv", info, 10, 14));
        Assert.Equal(
            [new VideoPacket(8.5, true), new VideoPacket(9, false)],
            FfmpegClient.ParseVideoPackets("""{"packets":[{"pts_time":"10.000000","flags":"K__"},{"pts_time":"10.500000","flags":"___"},{"flags":"___"}]}""", 1.5));
    }

    [Fact]
    public void ShownFrameTimes_AreReadFromTheMainVideo_AndCountedFromTheContentsStart()
    {
        var info = new FfprobeMediaInfo { VideoStreamCount = 2, CoverStreamPositions = [0], StartSeconds = 1.5 };

        Assert.Equal(
            ["-threads", "0", "-select_streams", "v:1", "-read_intervals", "11.5%12.5", "-show_entries", "frame=pts_time", "in.mkv"],
            FfmpegClient.BuildShownFrameTimesArguments("in.mkv", info, 10, 11));
        Assert.Equal([9, 8.5], FfmpegClient.ParseShownFrameTimes("""{"frames":[{"pts_time":"10.500000"},{"pts_time":"10.000000"},{}]}""", 1.5));
        Assert.Null(FfmpegClient.ParseShownFrameTimes("""{"frames":[{"pts_""", 1.5));
    }

    /// <summary>A client whose ffmpeg and ffprobe are this shell script, in <paramref name="dir"/>.</summary>
    private static async Task<FfmpegClient> ScriptedClientAsync(TempDirectory dir, string script)
    {
        var path = Path.Combine(dir.Path, "tool");
        await File.WriteAllTextAsync(path, "#!/bin/sh\n" + script);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var resolver = Substitute.For<IFfmpegBinaryResolver>();
        resolver.FfmpegPath.Returns(path);
        resolver.FfprobePath.Returns(path);
        return TestServices.FfmpegClient(resolver);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task CutAsync_GivesFfmpegTheChapters_AndDeletesTheirFileAfterwards(int exitCode)
    {
        if (OperatingSystem.IsWindows()) return;
        using var dir = new TempDirectory();
        var (passed, seen) = (Path.Combine(dir.Path, "passed"), Path.Combine(dir.Path, "seen"));
        // The second input, after "-hide_banner -nostdin -y -i in.mp4 -i".
        var client = await ScriptedClientAsync(dir, $"printf %s \"$7\" > '{passed}'\ncat \"$7\" > '{seen}'\necho 'no space left' >&2\nexit {exitCode}\n");
        const string chapters = ";FFMETADATA1\n[CHAPTER]\ntitle=日本語\n";

        var result = await client.CutAsync(
            new FfmpegCutRequest("in.mp4", new FfprobeMediaInfo { DurationSeconds = 200 }, [(0, 20)], chapters, Path.Combine(dir.Path, "out.mp4")), progress: null);

        Assert.Equal(exitCode == 0, result.Success);
        Assert.Equal(chapters, await File.ReadAllTextAsync(seen));
        var metadataPath = await File.ReadAllTextAsync(passed);
        Assert.EndsWith(".metadata.txt", metadataPath);
        Assert.False(File.Exists(metadataPath));
    }

    [Theory]
    [InlineData("""{"packets":[{"pts_time":"11.500000","flags":"K__"},{"pts_time":"12.000000","flags":"___"}]}""", 0, true)]
    [InlineData("""{"packets":[{"pts_time":"11.5""", 0, false)] // cut off
    [InlineData("""{"packets":[{"pts_time":"11.500000","flags":"K__"}]}""", 1, false)]
    public async Task ProbeVideoPacketsAsync_ReturnsThePackets_OrNullWhenFfprobeFails(string output, int exitCode, bool readable)
    {
        if (OperatingSystem.IsWindows()) return;
        using var dir = new TempDirectory();
        var asked = Path.Combine(dir.Path, "asked");
        var client = await ScriptedClientAsync(dir, $"echo \"$@\" > '{asked}'\necho '{output}'\nexit {exitCode}\n");

        var packets = await client.ProbeVideoPacketsAsync("in.mkv", new FfprobeMediaInfo { VideoStreamCount = 1, StartSeconds = 1.5 }, 10, 14);

        Assert.Equal(readable ? [new VideoPacket(10, true), new VideoPacket(10.5, false)] : null, packets);
        Assert.Contains("-read_intervals 11.5%15.5", await File.ReadAllTextAsync(asked));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)] // broke off, so the frames that did come out say nothing about the rest
    public async Task DecodeFrameTimesAsync_CountsFromTheStartOfTheFile_OrReturnsNullWhenFfmpegFails(int exitCode)
    {
        if (OperatingSystem.IsWindows()) return;
        using var dir = new TempDirectory();
        // Lines as ffmpeg writes them; it counts from where it was told to seek to.
        var client = await ScriptedClientAsync(dir, $"""
            cat >&2 <<'END'
            Stream mapping:
            [Parsed_showinfo_0 @ 0x7f7de800fdc0] config in time_base: 1/12800, frame_rate: 25/1
            [Parsed_showinfo_0 @ 0x7f7de800fdc0] n:   0 pts:      0 pts_time:0       duration:    512 duration_time:0.04    fmt:yuv420p
            [Parsed_showinfo_0 @ 0x7f7de800fdc0] n:   1 pts:    512 pts_time:0.04    duration:    512 duration_time:0.04    fmt:yuv420p
            END
            exit {exitCode}

            """);

        var times = await client.DecodeFrameTimesAsync("in.mp4", 98.5, 103);

        Assert.Equal(exitCode == 0 ? [98.5, 98.54] : null, times);
    }
}
