using Javbuddy.Data;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Benchmarks;

/// <summary>Keeps the harness, which fills, changes and replaces data, away from a real Javbuddy database.</summary>
internal static class DatabaseGuard
{
    /// <summary>Why the database must not be used, or null when it is empty (to be seeded) or one the harness filled. Only reads.</summary>
    public static async Task<string?> FindProblemAsync(Func<AppDbContext> createContext, bool seed)
    {
        await using var db = createContext();
        // No migration applied: a new database, without any of the tables read below.
        var isNew = !(await db.Database.GetAppliedMigrationsAsync()).Any();
        if (seed)
        {
            return isNew || !(await db.Movies.AnyAsync() || await db.Actors.AnyAsync() || await db.Tags.AnyAsync())
                ? null
                : "--seed needs an empty database, and this one already holds movies, actors or tags. Nothing was changed.";
        }

        // The seeder's first actor; restoring another backup with --restore-from replaces it, so seed again after that.
        var first = isNew ? null : await db.Actors.OrderBy(a => a.Id).Select(a => new { a.FirstName, a.LastName }).FirstOrDefaultAsync();
        return first is { FirstName: "Name0", LastName: "Family0" }
            ? null
            : "This database wasn't filled by the benchmark's --seed, so it may be a real library. Nothing was changed. Use --seed on a new, empty database.";
    }
}
