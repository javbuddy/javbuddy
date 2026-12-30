using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;

namespace Javbuddy.Screenshots;

/// <summary>Makes the demo movies' videos with ffmpeg: slowly turning colours, in full length but with few frames. WebM, since
/// Playwright's Chromium can't play H.264.</summary>
internal static class DemoVideos
{
    public static async Task CreateAsync(DemoMovie movie, string path, string workFolder)
    {
        if (File.Exists(path)) return;

        var partial = path + ".part";
        var hue = DemoArt.HueOf(movie);
        // All but the featured movie repeat their first minutes, which takes a fraction of the time.
        var seconds = movie.Code == DemoData.Featured ? movie.Seconds : 600;
        List<string> input, filter;
        if (movie.Code == DemoData.Vr)
        {
            var room = Path.Combine(workFolder, "room.png");
            await File.WriteAllBytesAsync(room, DemoArt.VrRoom(1536));
            input = ["-loop", "1", "-framerate", "0.5", "-i", room];
            filter = [];
        }
        else
        {
            // The featured movie's frames tell their time, so its previews can be compared with what they are labelled with.
            var isFeatured = movie.Code == DemoData.Featured;
            var size = isFeatured ? "1280x720" : "640x360";
            var rate = isFeatured ? "1" : "0.5";
            string Color(float offset, float light) => "0x" + SkiaSharp.SKColor.FromHsl((hue + offset) % 360, 60, light).ToString()[3..];
            input = ["-f", "lavfi", "-i", $"gradients=size={size}:rate={rate}:nb_colors=4:c0={Color(0, 18)}:c1={Color(50, 45)}:c2={Color(120, 55)}:c3={Color(200, 25)}:seed={movie.Seconds}:speed=0.02"];
            filter = isFeatured
                ? ["-vf", "drawtext=text='%{pts\\:gmtime\\:0\\:%T}':fontsize=88:fontcolor=white:box=1:boxcolor=black@0.45:boxborderw=24:x=(w-text_w)/2:y=(h-text_h)/2"]
                : [];
        }

        await RunAsync([.. input, "-t", seconds.ToString(CultureInfo.InvariantCulture), .. filter,
            "-c:v", "libvpx", "-deadline", "realtime", "-cpu-used", "8", "-b:v", "600k", "-g", "10", "-pix_fmt", "yuv420p", "-threads", "2", "-f", "webm", partial]);
        if (seconds < movie.Seconds)
        {
            var start = path + ".start";
            File.Move(partial, start, overwrite: true);
            await RunAsync(["-stream_loop", "-1", "-i", start, "-t", movie.Seconds.ToString(CultureInfo.InvariantCulture), "-c", "copy", "-f", "webm", partial]);
            File.Delete(start);
        }
        PadTo(partial, movie.Size);
        File.Move(partial, path);
    }

    /// <summary>Grows the file to the size a real one would have with one empty element, which players skip. The file is sparse,
    /// so this takes no room on the disk.</summary>
    private static void PadTo(string path, long size)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Write);
        const int headerLength = 9;
        var padding = size - file.Length - headerLength;
        if (padding <= 0) return;

        // EBML: the Void element's id, then its length in eight bytes, the first of which tells so.
        Span<byte> header = stackalloc byte[headerLength];
        header[0] = 0xEC;
        BinaryPrimitives.WriteInt64BigEndian(header[1..], padding);
        header[1] = 0x01;
        file.Seek(0, SeekOrigin.End);
        file.Write(header);
        file.SetLength(size);
    }

    private static async Task RunAsync(IEnumerable<string> arguments)
    {
        using var process = Process.Start(new ProcessStartInfo("ffmpeg", ["-hide_banner", "-loglevel", "error", "-nostdin", "-y", .. arguments]) { RedirectStandardError = true })!;
        var errors = await process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        if (process.ExitCode != 0) throw new InvalidOperationException($"ffmpeg failed: {errors}");
    }
}
