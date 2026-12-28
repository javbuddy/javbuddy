using Javbuddy.Models;
using Javbuddy.Services.Movies;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Tests.Services.Movies;

public class DeletedMovieHistoryTests
{
    [Fact]
    public async Task GetMatchesAsync_ReturnsOnlyCandidateMatchesWithoutTracking()
    {
        using var factory = new TestDbContextFactory();
        await using (var db = await factory.CreateDbContextAsync())
        {
            foreach (var code in new[] { "ABC-00123", "XYZ-999", "DEF-456" })
                await DeletedMovieHistory.RecordAsync(db, new Movie { Code = code }, DateTime.UtcNow);
            await db.SaveChangesAsync();
        }

        await using var readDb = await factory.CreateDbContextAsync();
        var matches = await DeletedMovieHistory.GetMatchesAsync(readDb, ["abc123", "def-456", "MISSING-1"]);
        Assert.Equal(["ABC-00123", "DEF-456"], matches.Select(m => m.Code).Order().ToArray());
        Assert.Empty(readDb.ChangeTracker.Entries());
        Assert.Empty(await DeletedMovieHistory.GetMatchesAsync(readDb, []));
    }

    [Fact]
    public async Task ClearAsync_KeepsTheRecordOfAnotherReleaseOfTheSameDay()
    {
        using var factory = new TestDbContextFactory();
        await using (var db = await factory.CreateDbContextAsync())
        {
            foreach (var code in new[] { "1pondo-010120_001", "1pondo-010120_002" })
                await DeletedMovieHistory.RecordAsync(db, new Movie { Code = code }, DateTime.UtcNow);
            await db.SaveChangesAsync();

            await DeletedMovieHistory.ClearAsync(db, "1pondo-010120-001");
            await db.SaveChangesAsync();
        }

        await using var readDb = await factory.CreateDbContextAsync();
        Assert.Equal("1pondo-010120_002", (await readDb.DeletedMovies.SingleAsync()).Code);
    }

    [Fact]
    public async Task UpdateCanonicalKeysAsync_CorrectsOnlyTheKey_AndTheSecondRunChangesNothing()
    {
        using var factory = new TestDbContextFactory();
        var at = new DateTime(2026, 11, 1, 4, 0, 0, DateTimeKind.Utc);
        DeletedMovie Record(string code, string key) => new()
        {
            Code = code,
            NormalizedCode = CodeNormalization.Normalize(code),
            CanonicalKey = key,
            Title = $"Title of {code}",
            MetaTitle = $"Fetched title of {code}",
            DeletedAt = at,
            PreviousStatus = MovieStatus.Got,
        };
        await using (var db = await factory.CreateDbContextAsync())
        {
            db.DeletedMovies.AddRange(
                Record("1pondo-010120_001", "PONDO-10120"), Record("1pondo-010120_002", "PONDO-10120"), Record("ABC-00123", "ABC-123"));
            await db.SaveChangesAsync();
        }

        await using (var db = await factory.CreateDbContextAsync())
            Assert.Equal(2, await DeletedMovieHistory.UpdateCanonicalKeysAsync(db));
        await using (var db = await factory.CreateDbContextAsync())
            Assert.Equal(0, await DeletedMovieHistory.UpdateCanonicalKeysAsync(db));

        await using var readDb = await factory.CreateDbContextAsync();
        Assert.Equal(
            [
                ("1pondo-010120_001", "1PONDO010120_001", "1PONDO-010120-001", "Title of 1pondo-010120_001", "Fetched title of 1pondo-010120_001", at, MovieStatus.Got),
                ("1pondo-010120_002", "1PONDO010120_002", "1PONDO-010120-002", "Title of 1pondo-010120_002", "Fetched title of 1pondo-010120_002", at, MovieStatus.Got),
                ("ABC-00123", "ABC00123", "ABC-123", "Title of ABC-00123", "Fetched title of ABC-00123", at, MovieStatus.Got),
            ],
            (await readDb.DeletedMovies.OrderBy(m => m.Id).ToListAsync())
                .Select(m => (m.Code, m.NormalizedCode, m.CanonicalKey, m.Title, m.MetaTitle, m.DeletedAt, m.PreviousStatus)));
    }
}
