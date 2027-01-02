using Javbuddy.Models;
using Javbuddy.Services.Movies;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Tests.Services.Movies;

/// <summary>The Movies grid with a release year filter, which SQLite would otherwise always serve from the release date
/// index: by date added that means sorting every match for one page.</summary>
public sealed class MovieGridQueryPlanTests : IDisposable
{
    private readonly SqliteSelectRecorder recorder = new();
    private readonly TestDbContextFactory factory;
    private readonly MovieGridQueryService service;

    public MovieGridQueryPlanTests()
    {
        factory = new TestDbContextFactory(recorder);
        service = TestServices.MovieGridQueryService(factory);
    }

    public void Dispose() => factory.Dispose();

    [SqliteTheory]
    [InlineData(2010, 2024, true)]
    [InlineData(2010, 2024, false)]
    // From 2010 on, newest first, needs no help: SQLite walks the movies by date added either way.
    [InlineData(2010, null, false)]
    [InlineData(null, 2024, true)]
    [InlineData(null, 2024, false)]
    public async Task ByDateAdded_AYearFilterWalksTheMoviesByDateAdded(int? min, int? max, bool descending)
    {
        var plan = await PlanAsync(() => service.GetRangeAsync(Years(min, max), new MovieGridSort("added", descending, 1), 0, 60));

        Assert.Contains(plan, step => step.StartsWith("SCAN", StringComparison.Ordinal) && step.EndsWith("IX_Movies_DateAdded_Id", StringComparison.Ordinal));
        Assert.DoesNotContain("USE TEMP B-TREE FOR ORDER BY", plan);
    }

    [SqliteFact]
    public async Task TheReleaseDateSort_AndTheCount_LookTheYearsUp()
    {
        Func<Task>[] queries =
        [
            () => service.GetRangeAsync(Years(2010, 2024), new MovieGridSort("release", true, 1), 0, 60),
            () => service.CountAsync(Years(2010, 2024)),
        ];
        foreach (var query in queries)
        {
            Assert.Contains(await PlanAsync(query), step => step.StartsWith("SEARCH", StringComparison.Ordinal) && step.Contains("IX_Movies_MetaReleaseDate_Id", StringComparison.Ordinal));
        }
    }

    [Theory]
    [InlineData(2010, 2011, "TEST-10A,TEST-10B,TEST-11")]
    [InlineData(2011, null, "TEST-11,TEST-12")]
    [InlineData(null, 2010, "TEST-09,TEST-10A,TEST-10B")]
    [InlineData(1, null, "TEST-09,TEST-10A,TEST-10B,TEST-11,TEST-12")]
    [InlineData(null, 9999, "TEST-09,TEST-10A,TEST-10B,TEST-11,TEST-12")]
    [InlineData(0, 0, "")]
    public async Task AYearFilter_KeepsTheSameMoviesForEverySort_AndNeverAnUndatedOne(int? min, int? max, string expected)
    {
        await factory.AddRangeAsync(
            Released("TEST-09", new(2009, 12, 31)), Released("TEST-10A", new(2010, 1, 1)), Released("TEST-10B", new(2010, 12, 31, 23, 59, 59)),
            Released("TEST-11", new(2011, 12, 31)), Released("TEST-12", new(2012, 1, 1)), new Movie { Code = "TEST-NONE" });

        foreach (var field in new[] { "added", "release", "code" })
        {
            var movies = await service.GetRangeAsync(Years(min, max), new MovieGridSort(field, false, 1), 0, 60);
            Assert.Equal(expected, string.Join(',', movies.Select(m => m.Code).Order(StringComparer.Ordinal)));
            Assert.Equal(movies.Count, await service.CountAsync(Years(min, max)));
        }
    }

    [SqliteFact]
    public async Task AReleaseDateFilter_IsLookedUpLikeAYearOne()
    {
        var dates = new MovieGridFilter(ReleasedFrom: new(2010, 1, 1), ReleasedTo: new(2024, 12, 31));

        foreach (var sort in new[] { "release", "added" })
        {
            var plan = await PlanAsync(() => service.GetRangeAsync(dates, new MovieGridSort(sort, true, 1), 0, 60));
            Assert.Equal(await PlanAsync(() => service.GetRangeAsync(Years(2010, 2024), new MovieGridSort(sort, true, 1), 0, 60)), plan);
            Assert.Equal(sort == "release", plan.Any(step => step.Contains("IX_Movies_MetaReleaseDate_Id", StringComparison.Ordinal)));
        }
    }

    private static Movie Released(string code, DateTime date) => new() { Code = code, MetaReleaseDate = DateTime.SpecifyKind(date, DateTimeKind.Utc) };

    private static MovieGridFilter Years(int? min, int? max) => new(Ranges: new MovieRangeSelection { ReleaseYear = new IntRange(min, max) });

    /// <summary>The plan of the first SELECT, which picks the page's movies or counts them.</summary>
    private async Task<List<string>> PlanAsync(Func<Task> query)
    {
        recorder.Selects.Clear();
        await query();
        var (sql, parameters) = recorder.Selects[0];
        await using var db = await factory.CreateDbContextAsync();
        await db.Database.OpenConnectionAsync();
        return await SqliteSelectRecorder.PlanAsync(db, sql, parameters);
    }
}
