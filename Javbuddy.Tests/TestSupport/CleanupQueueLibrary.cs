using Javbuddy.Data;
using Javbuddy.Models;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Tests.TestSupport;

/// <summary>A library for the Cleanup queue: movies of the same size, of the same date, of no known size, reviewed, favorite
/// (CLN-01 and CLN-02), and every kind the queue leaves out.</summary>
internal sealed record CleanupQueueLibrary(int PlainActorId, int FavoriteActorId, IReadOnlyDictionary<string, int> MovieIds)
{
    public const long Gigabyte = 1_000_000_000;

    /// <summary>The queue without an actor, largest first.</summary>
    public static readonly string[] LargestFirst = ["CLN-02", "CLN-01", "CLN-03", "CLN-11", "CLN-04", "CLN-05", "CLN-06"];

    /// <summary>The same, oldest first.</summary>
    public static readonly string[] OldestFirst = ["CLN-04", "CLN-02", "CLN-03", "CLN-11", "CLN-01", "CLN-05", "CLN-06"];

    public static async Task<CleanupQueueLibrary> SeedAsync(IDbContextFactory<AppDbContext> dbFactory)
    {
        static DateTime Day(int month) => new(2024, month, 1, 0, 0, 0, DateTimeKind.Utc);
        var now = DateTime.UtcNow;
        var plain = new Actor { FirstName = "Jane", LastName = "Example" };
        var favorite = new Actor { FirstName = "Mia", LastName = "Sample", IsFavorite = true, Aliases = { new ActorAlias { Name = "Mia Alias" } } };
        await dbFactory.AddRangeAsync(plain, favorite);

        Movie[] movies =
        [
            Got(1, 5, Day(3), plain),
            Got(2, 9, Day(1), plain),
            Got(3, 5, Day(1)),
            // Never seen on disk, so it goes by when it was added to Javbuddy.
            Got(4, null, null),
            Got(5, 0, Day(5)),
            Got(6, null, Day(5)),
            // Left out: a favorite linked, and one only named in the cast.
            Got(7, 20, Day(1), favorite),
            Got(8, 30, Day(1)),
            Got(9, 40, Day(1)),
            Got(10, 40, Day(1)),
            // Its snooze has ended.
            Got(11, 5, Day(1)),
            Got(12, 50, Day(1)),
            Got(13, 7, Day(2), plain, favorite),
        ];
        movies[0].IsFavorite = true;
        movies[0].LastReviewedAt = Day(6);
        movies[1].IsFavorite = true;
        movies[1].MetaTitle = "Example title";
        movies[1].MetaActresses = "Jane Example, Unlinked Name";
        movies[3].CreatedAt = new DateTime(2023, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        movies[4].LastReviewedAt = Day(7);
        movies[7].MetaActresses = "Unlinked Name, Mia Alias";
        movies[8].CleanupBlacklisted = true;
        movies[9].CleanupSnoozedUntil = now.AddDays(30);
        movies[10].CleanupSnoozedUntil = now.AddDays(-1);
        movies[11].Status = MovieStatus.Missing;
        movies[12].LastReviewedAt = Day(8);
        foreach (var movie in movies) await dbFactory.AddAsync(movie);
        return new CleanupQueueLibrary(plain.Id, favorite.Id, movies.ToDictionary(m => m.Code!, m => m.Id));

        static Movie Got(int number, long? gigabytes, DateTime? added, params Actor[] cast)
        {
            var movie = new Movie { Code = $"CLN-{number:D2}", Status = MovieStatus.Got, LocalFileSizeBytes = gigabytes * Gigabyte, FileAddedAt = added };
            foreach (var actor in cast) movie.MovieActors.Add(new MovieActor { ActorId = actor.Id });
            return movie;
        }
    }
}
