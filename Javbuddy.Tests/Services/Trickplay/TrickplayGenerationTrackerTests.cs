using Javbuddy.Services.Trickplay;

namespace Javbuddy.Tests.Services.Trickplay;

public class TrickplayGenerationTrackerTests
{
    private readonly TrickplayGenerationTracker tracker = new();
    private readonly List<TrickplayTarget> changes = [];

    public TrickplayGenerationTrackerTests() => tracker.Changed += changes.Add;

    [Fact]
    public void ARunOnAFileNoLongerMain_IsHidden_UntilThatFileIsMainAgain()
    {
        var tracker = new TrickplayGenerationTracker();
        var movie = new TrickplayTarget(1);
        var clip = TrickplayTarget.ForHighlight(1, 10, 20);
        var otherMovie = new TrickplayTarget(2);
        using var run = tracker.Start(movie, "old");
        using var clipRun = tracker.Start(clip, "old");
        using var other = tracker.Start(otherMovie, "old");
        var changes = new List<TrickplayTarget>();
        tracker.Changed += changes.Add;

        tracker.SetMainFile(1, "new");
        run.Report(40);

        Assert.Null(tracker.Get(movie));
        Assert.Null(tracker.Get(clip));
        Assert.NotNull(tracker.Get(otherMovie));
        Assert.Equal(2, changes.Count);

        tracker.SetMainFile(1, "old");

        Assert.Equal(40, tracker.Get(movie)?.Percent);
    }

    [Fact]
    public void ARun_IsGenerating_WithWholePercents_UntilDisposed()
    {
        var target = new TrickplayTarget(7);

        using (var run = tracker.Start(target))
        {
            Assert.Equal(new TrickplayGenerating(null), tracker.Get(target));
            run.Report(12.9);
            Assert.Equal(new TrickplayGenerating(12), tracker.Get(target));
            // ffmpeg reports several times a second; only a new whole percent is a change.
            run.Report(12.2);
            run.Report(140);
            Assert.Equal(new TrickplayGenerating(100), tracker.Get(target));
        }

        Assert.Null(tracker.Get(target));
        Assert.Equal([target, target, target, target], changes);
    }

    [Fact]
    public void AReportAfterTheRunEnded_DoesntBringItBack()
    {
        var target = new TrickplayTarget(7);
        var run = tracker.Start(target);
        run.Dispose();
        run.Report(50);
        run.Dispose();

        Assert.Null(tracker.Get(target));
        Assert.Equal(2, changes.Count);
    }

    [Fact]
    public void AMoviesSet_AndItsHighlightsSets_AreSeparate()
    {
        using var clip = tracker.Start(TrickplayTarget.ForHighlight(7, 100, 130.5));

        Assert.Null(tracker.Get(new TrickplayTarget(7)));
        Assert.NotNull(tracker.Get(TrickplayTarget.ForHighlight(7, 100, 130.5)));
        Assert.Null(tracker.Get(TrickplayTarget.ForHighlight(7, 100, 131)));
    }
}
