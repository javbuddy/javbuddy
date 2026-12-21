namespace Javbuddy.Services.Ffmpeg;

/// <summary>Caps how many ffmpeg processes run at once in one lane. The scene-media, trickplay, VR-merge and
/// scene-detection jobs each have their own queue, so without a shared cap they all decode video together; a decode can
/// use every core and holds a lot of memory, so the extra processes only slow each other down. There are two lanes of
/// one slot each: <see cref="Long"/> for whole-file decodes, <see cref="Short"/> for stills, hover previews
/// and highlight-clip trickplay, so those stay quick while an hours-long job runs. ffprobe and the stream-copy jobs (VR merge, clip export, chapter remux, dts2pts repair) use little CPU and are not gated, so
/// scanning keeps going too. The lanes are static because the client itself is scoped, so the cap has to live outside
/// it.</summary>
public sealed class FfmpegGate(int maxConcurrency, string name = "custom")
{
    public const string LongName = "long";
    public const string ShortName = "short";

    /// <summary>The gate label used for runs that go through no gate (ffprobe and the stream-copy jobs: VR merge, clip export, the dts2pts repair and chapter remux).</summary>
    public const string UngatedName = "none";

    /// <summary>Low-cardinality label for this lane in metrics.</summary>
    public string Name { get; } = name;

    /// <summary>Whole-file work: full trickplay and scene detection (stream-copy jobs such as VR merge, clip export, the dts2pts repair and chapter remux are ungated).</summary>
    public static FfmpegGate Long { get; } = new(1, LongName);

    /// <summary>A few seconds of video: scene stills, hover previews and highlight-clip trickplay.</summary>
    public static FfmpegGate Short { get; } = new(1, ShortName);

    private readonly SemaphoreSlim slots = new(maxConcurrency, maxConcurrency);

    /// <summary>Waits for a free slot; dispose the result to give it back.</summary>
    public async Task<IDisposable> EnterAsync(CancellationToken ct)
    {
        await slots.WaitAsync(ct);
        return new Slot(slots);
    }

    /// <summary>A slot if one is free right now, else null (without waiting).</summary>
    public IDisposable? TryEnter() => slots.Wait(0) ? new Slot(slots) : null;

    private sealed class Slot(SemaphoreSlim slots) : IDisposable
    {
        private int released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref released, 1) == 0) slots.Release();
        }
    }
}

/// <summary>Wall-clock limits for ffmpeg/ffprobe runs that would otherwise wait for the caller's (shutdown) token only.
/// <see cref="Probe"/> covers every ffprobe run, <see cref="Short"/> the short-lane stills and hover previews, and
/// <see cref="ForClip"/> a highlight clip's trickplay. Long full-file decodes (trickplay sheets, scene detection, concat, remux)
/// have no limit: their duration scales with the file and hardware, and a wrong guess would kill a legitimate encode.</summary>
public sealed record FfmpegTimeouts(TimeSpan Probe, TimeSpan Short)
{
    /// <summary>Wall-clock seconds allowed per second of clip, on top of <see cref="Short"/>. A highlight's trickplay is a full decode
    /// of up to 15 minutes of video, which an 8K file at below-normal priority on a small CPU can take several times real time
    /// to get through; the limit only has to catch a run that is stuck, not a slow one.</summary>
    public const int ClipSecondsPerMediaSecond = 8;

    public FfmpegTimeouts() : this(TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(2)) { }

    /// <summary>The limit for a highlight clip's trickplay covering <paramref name="lengthSeconds"/> of video.</summary>
    public TimeSpan ForClip(double lengthSeconds) =>
        Short + TimeSpan.FromSeconds(Math.Max(lengthSeconds, 0) * ClipSecondsPerMediaSecond);
}
