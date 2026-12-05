using System.Collections.Concurrent;
using Javbuddy.Services.SceneMedia;

namespace Javbuddy.Services.Trickplay;

/// <summary>Which trickplay set: a movie's whole main file, or (with Clip) a highlight's own set for
/// that range of it, keyed like its media by HighlightMediaService.Window.</summary>
public readonly record struct TrickplayTarget(int MovieId, SceneMediaWindow? Clip = null)
{
    public static TrickplayTarget ForHighlight(int movieId, double startSeconds, double endSeconds) =>
        new(movieId, HighlightMediaService.Window(startSeconds, endSeconds, default));
}

/// <summary>A set being generated, and how far ffmpeg is through it: whole percent, null until it
/// first reports.</summary>
public sealed record TrickplayGenerating(int? Percent);

/// <summary>The trickplay sets being generated right now and their progress, so a
/// player's scrub-bar preview can show it and pick the set up once it's written. Only running jobs
/// are tracked, not queued ones. TrickplayGenerator reports every run, movie or highlight. A run
/// whose file stops being the movie's main one carries on, but is no longer shown.</summary>
public sealed class TrickplayGenerationTracker
{
    private readonly ConcurrentDictionary<TrickplayTarget, Run> running = new();

    /// <summary>Raised, on the generating thread, when a set starts, moves to another whole percent,
    /// or finishes (written or not); and when a run is hidden or shown again.</summary>
    public event Action<TrickplayTarget>? Changed;

    /// <summary>Null when the set isn't being generated.</summary>
    public TrickplayGenerating? Get(TrickplayTarget target) => running.GetValueOrDefault(target)?.Shown;

    /// <summary>Tracks the target until the returned run is disposed. <paramref name="fileIdentity"/>
    /// is the identity of the video file it reads.</summary>
    public Run Start(TrickplayTarget target, string? fileIdentity = null)
    {
        var run = new Run(this, target, fileIdentity);
        running[target] = run;
        Changed?.Invoke(target);
        return run;
    }

    /// <summary>The movie's main file now has <paramref name="identity"/> (null: none known): runs
    /// reading another file are hidden, and one reading this file again is shown.</summary>
    public void SetMainFile(int movieId, string? identity)
    {
        foreach (var (target, run) in running)
        {
            if (target.MovieId == movieId && run.SetMainFile(identity)) Changed?.Invoke(target);
        }
    }

    public sealed class Run(TrickplayGenerationTracker tracker, TrickplayTarget target, string? fileIdentity) : IDisposable
    {
        // A late report from ffmpeg's stderr reader mustn't bring a finished run back.
        private readonly Lock gate = new();
        private bool disposed;
        private bool hidden;
        private int? percent;

        internal TrickplayGenerating? Shown
        {
            get
            {
                lock (gate)
                {
                    return disposed || hidden ? null : new TrickplayGenerating(percent);
                }
            }
        }

        internal bool SetMainFile(string? identity)
        {
            lock (gate)
            {
                var hide = fileIdentity is not null && fileIdentity != identity;
                if (disposed || hide == hidden) return false;
                hidden = hide;
                return true;
            }
        }

        public void Report(double percentComplete)
        {
            var whole = (int)Math.Clamp(Math.Floor(percentComplete), 0, 100);
            lock (gate)
            {
                if (disposed || whole == percent) return;
                percent = whole;
                if (hidden) return;
            }
            tracker.Changed?.Invoke(target);
        }

        public void Dispose()
        {
            lock (gate)
            {
                if (disposed) return;
                disposed = true;
                tracker.running.TryRemove(new KeyValuePair<TrickplayTarget, Run>(target, this));
            }
            tracker.Changed?.Invoke(target);
        }
    }
}
