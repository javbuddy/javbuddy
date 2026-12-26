using Javbuddy.Models;
using Javbuddy.Services.Movies;
using Javbuddy.Services.Statistics;

namespace Javbuddy.Tests.Services.Statistics;

public class DeletionSavingsTests
{
    private static readonly DateTime Since = new(2026, 1, 1);

    private static MovieFileDeletion Deletion(string code, long bytes, DateTime? at = null) =>
        new() { Code = code, FreedBytes = bytes, DeletedAt = at ?? Since };

    private static DeletionSavings Compute(MovieFileDeletion[] deletions, params string[] codesWithFile) =>
        DeletionSavings.Compute(deletions, codesWithFile.Select((code, i) => new TrackedMovieRef(i, code, MovieStatus.Got)), Since, 2);

    [Theory]
    [InlineData("ABC-123")]
    [InlineData("abc123")]
    [InlineData("ABC-00123")]
    public void MovieDownloadedAgain_DoesNotCount(string code)
    {
        var saved = Compute([Deletion("ABC-123", 500), Deletion("ABC-124", 300)], code);

        Assert.Equal((300, 1), (saved.Bytes, saved.Movies));
        Assert.Equal("ABC-124", Assert.Single(saved.TopMovies).Label);
        Assert.Equal(new MonthStat(Since, 1, 300), saved.PerMonth[0]);
    }

    [Fact]
    public void MovieDeletedMoreThanOnce_CountsItsLatestDeletion()
    {
        var saved = Compute([Deletion("ABC-123", 900), Deletion("ABC-00123", 400, Since.AddMonths(2)), Deletion("ABC-123", 700, Since.AddMonths(1))]);

        Assert.Equal((400, 1), (saved.Bytes, saved.Movies));
        Assert.Equal([0, 0, 400], saved.PerMonth.Take(3).Select(m => m.Bytes));
    }

    [Fact]
    public void ListsTheBiggestMovies_AndTheMonthsSince()
    {
        var saved = Compute([Deletion("A-1", 100, Since.AddTicks(-1)), Deletion("B-1", 400, Since.AddMonths(1)), Deletion("C-1", 200)]);

        Assert.Equal([new("B-1", 1, 400), new("C-1", 1, 200)], saved.TopMovies);
        Assert.Equal([new(Since, 1, 200), new(Since.AddMonths(1), 1, 400), new(Since.AddMonths(2), 0)], saved.PerMonth.Take(3));
        Assert.Equal(12, saved.PerMonth.Count);
        Assert.Equal((700, 3), (saved.Bytes, saved.Movies));
    }
}
