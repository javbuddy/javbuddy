using Javbuddy.Models;
using Javbuddy.Services.Statistics;

namespace Javbuddy.Tests.Services.Statistics;

public class SceneRemovalSavingsTests
{
    private static readonly DateTime Since = new(2026, 1, 1);

    private static CompletedSceneRemoval Removal(int id, long originalBytes, long newBytes, DateTime? at = null) => new()
    {
        Id = id,
        OriginalBytes = originalBytes,
        NewBytes = newBytes,
        // A second per byte.
        OriginalDurationSeconds = originalBytes,
        NewDurationSeconds = newBytes,
        RemovedScenes = 1,
        RemovedAt = at ?? Since,
    };

    private static SceneRemovalSavings Compute(params TrimmedMovie[] movies) => SceneRemovalSavings.Compute(movies, Since, TimeZoneInfo.Utc, 2);

    [Fact]
    public void MovieCutTwice_CountsOnce_AgainstItsFirstSize()
    {
        var saved = Compute(new TrimmedMovie("A", 500, [Removal(2, 800, 500), Removal(1, 1000, 800)]));

        Assert.Equal((500, 1, 2, 50.0), (saved.Bytes, saved.Movies, saved.Scenes, saved.PercentOfOriginal));
    }

    [Fact]
    public void CutAgainAfterANewDownload_OnlyTheLatestCounts()
    {
        var saved = Compute(new TrimmedMovie("A", 700, [Removal(1, 1000, 400), Removal(2, 1000, 700)]));

        Assert.Equal((300, 1), (saved.Bytes, saved.Scenes));
    }

    [Fact]
    public void UnknownLength_Counts() =>
        Assert.Equal(400, Compute(new TrimmedMovie("A", null, [Removal(1, 1000, 600)])).Bytes);

    [Fact]
    public void ListsTheBiggestMovies_AndTheMonthsSince()
    {
        var saved = Compute(
            new TrimmedMovie("A", 900, [Removal(1, 1000, 900, Since.AddTicks(-1))]),
            new TrimmedMovie("B", 600, [Removal(2, 1000, 600, Since.AddMonths(1))]),
            new TrimmedMovie("C", 800, [Removal(3, 1000, 800)]));

        Assert.Equal(["B", "C"], saved.TopMovies.Select(r => r.Label));
        Assert.Equal([new(Since, 1, 200), new(Since.AddMonths(1), 1, 400), new(Since.AddMonths(2), 0)], saved.PerMonth.Take(3));
        Assert.Equal(12, saved.PerMonth.Count);
        Assert.Equal(700, saved.Bytes);
    }

    [Fact]
    public void NoRemovals_IsAllZero()
    {
        var saved = Compute();

        Assert.Equal((0, 0, 0.0), (saved.Bytes, saved.BytesPerMovie, saved.PercentOfOriginal));
    }
}
