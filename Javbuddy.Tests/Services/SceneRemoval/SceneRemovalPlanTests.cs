using Javbuddy.Models;
using Javbuddy.Services.Ffmpeg;
using Javbuddy.Services.SceneRemoval;
using Javbuddy.Services.Scenes;

namespace Javbuddy.Tests.Services.SceneRemoval;

public class SceneRemovalPlanTests
{
    // Removes 100-200 (cut 100.1-195) and 500-600 (cut 500-592) of a 1000 s file.
    private static readonly SceneCut[] Cuts =
    [
        new(new RemovalRange(100, 200), 100.1, 195),
        new(new RemovalRange(500, 600), 500, 592),
    ];

    private static IReadOnlyList<ResolvedScene> Scenes(double duration, params (double Start, double? End)[] scenes) =>
        SceneRanges.ResolveEffectiveRanges(scenes.Select((s, i) => new Scene { Id = i + 1, StartSeconds = s.Start, EndSeconds = s.End }), duration);

    [Fact]
    public void Parts_IncludeLongGapsOnly()
    {
        var parts = SceneRemovalPlan.Parts(Scenes(100, (15, 40), (45, 60), (60, 80)), 100);

        Assert.Equal(
            [new(null, "No scene", 0, 15), new(1, "Scene 1", 15, 40), new(2, "Scene 2", 45, 60), new(3, "Scene 3", 60, 80), new(null, "No scene", 80, 100)],
            parts);
    }

    [Fact]
    public void Ranges_JoinNeighbours_AndTakeSliversAlong()
    {
        SceneRemovalPart[] parts = [new(1, "a", 5, 30), new(2, "b", 34, 50), new(null, "No scene", 50, 70), new(3, "c", 70, 95)];

        Assert.Equal([new RemovalRange(0, 50), new RemovalRange(70, 100)], SceneRemovalPlan.Ranges(parts, [parts[0], parts[1], parts[3]], 100));
    }

    [Fact]
    public void Ranges_NeverTakeAnUnselectedShortSceneAlong()
    {
        SceneRemovalPart[] parts = [new(1, "short", 0, 8), new(2, "a", 8, 40), new(3, "short", 40, 45), new(4, "b", 45, 95), new(5, "short", 95, 100)];

        Assert.Equal([new RemovalRange(8, 40), new RemovalRange(45, 95)], SceneRemovalPlan.Ranges(parts, [parts[1], parts[3]], 100));
    }

    [Fact]
    public void StillThere_NoticesAMovedScene()
    {
        SceneRemovalPart[] parts = [new(1, "a", 0, 30), new(2, "b", 30, 60)];

        Assert.True(SceneRemovalPlan.StillThere([parts[1]], parts));
        Assert.False(SceneRemovalPlan.StillThere([parts[1] with { EndSeconds = 61 }], parts));
        Assert.False(SceneRemovalPlan.StillThere([new(3, "c", 30, 60)], parts));
    }

    [Fact]
    public void StopAt_WaitsUntilNoKeptFrameNeedsALaterOne()
    {
        // I0 P4 B1 B2 B3, P8 B5 B6 B7, ... : after the P frame at 4 comes everything shown before it.
        double[] order = [0, 4, 1, 2, 3, 8, 5, 6, 7, 12, 9, 10, 11];
        VideoPacket[] packets = [.. order.Select(t => new VideoPacket(t, t == 0))];

        Assert.Equal(5, SceneRemovalPlan.StopAt(packets, 1.5));
        Assert.Equal(5, SceneRemovalPlan.StopAt(packets, 5));
        // The window ends at 12, so whether 9 is safe is known, but nothing after it is.
        Assert.Equal(9, SceneRemovalPlan.StopAt(packets, 8));
        Assert.Null(SceneRemovalPlan.StopAt(packets, 11.8));
        Assert.Null(SceneRemovalPlan.StopAt([], 1));
    }

    [Fact]
    public void ResumeAt_IsTheLastKeyframeInTime()
    {
        VideoPacket[] packets = [new(10, true), new(12, false), new(15, true), new(20, true)];

        Assert.Equal(15, SceneRemovalPlan.ResumeAt(packets, 19.9));
        Assert.Null(SceneRemovalPlan.ResumeAt(packets, 9));
    }

    [Fact]
    public void KeptAndJoins_CoverWhatStays()
    {
        var kept = SceneRemovalPlan.Kept(Cuts, 1000);

        Assert.Equal([new RemovalRange(0, 100.1), new RemovalRange(195, 500), new RemovalRange(592, 1000)], kept);
        Assert.Equal([100.1, 405.1], SceneRemovalPlan.Joins(kept).Select(j => Math.Round(j, 3)));
        Assert.Equal([new RemovalRange(20, 1000)], SceneRemovalPlan.Kept([new(new RemovalRange(0, 25), 0, 20)], 1000));
    }

    [Theory]
    [InlineData(50, 50)]
    [InlineData(100, 100)]
    [InlineData(150, 100.1)]
    [InlineData(200, 105.1)]
    [InlineData(700, 513.1)]
    public void Shift_ClosesTheGaps(double original, double expected) =>
        Assert.Equal(expected, SceneRemovalPlan.Shift(Cuts, original), 3);

    [Fact]
    public void Trim_ShortensClipsAtARemovedStretch()
    {
        Assert.Null(SceneRemovalPlan.Trim(Cuts, 100, 200));
        Assert.Null(SceneRemovalPlan.Trim(Cuts, 120, 130));
        Assert.Equal(new RemovalRange(90, 100), SceneRemovalPlan.Trim(Cuts, 90, 150));
        Assert.Equal(new RemovalRange(200, 250), SceneRemovalPlan.Trim(Cuts, 150, 250));
        Assert.Equal(new RemovalRange(50, 300), SceneRemovalPlan.Trim(Cuts, 50, 300));
        Assert.Equal(new RemovalRange(200, 500), SceneRemovalPlan.Trim(Cuts, 200, 500));
    }

    [Fact]
    public void Chapters_FollowTheCut_WithoutGapsAtTheJoins()
    {
        FfprobeChapterInfo[] chapters = [new(0, 100, "One"), new(100, 200, "Two"), new(200, 500, "Three"), new(500, 600, "Four"), new(600, 1000, null)];

        var result = SceneRemovalPlan.Chapters(chapters, Cuts);

        Assert.Equal(["One", "Three", null], result.Select(c => c.Title));
        Assert.Equal([0, 105.1, 413.1], result.Select(c => Math.Round(c.StartSeconds, 3)));
        Assert.Equal([105.1, 413.1, 813.1], result.Select(c => Math.Round(c.EndSeconds, 3)));
    }

    [Fact]
    public void Chapters_RemovedStart_BeginsAtZero()
    {
        SceneCut[] cuts = [new(new RemovalRange(0, 100), 0, 95)];

        var chapter = Assert.Single(SceneRemovalPlan.Chapters([new(0, 100, "One"), new(100, 200, "Two")], cuts));

        Assert.Equal((0, 105, "Two"), (chapter.StartSeconds, chapter.EndSeconds, chapter.Title));
    }
}
