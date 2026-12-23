using Javbuddy.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;

namespace Javbuddy.Benchmarks;

/// <summary>Keeps the harness, which fills, changes and replaces data, away from a real Javbuddy database.</summary>
internal static class DatabaseGuard
{
    /// <summary>Why the database must not be used, or null when it is empty (to be seeded) or one the harness filled. Only reads.</summary>
    public static async Task<string?> FindProblemAsync(Func<AppDbContext> createContext, bool seed)
    {
        await using var db = createContext();
        if (seed)
        {
            // Any table counts: another application's, or a Javbuddy that has settings but no movies yet. HasTables needs an
            // existing database (on SQLite it would create the file), and seeding creates a missing one.
            var creator = db.GetService<IRelationalDatabaseCreator>();
            return await creator.ExistsAsync() && await creator.HasTablesAsync()
                ? "--seed needs a new, empty database, and this one already has tables. Nothing was changed."
                : null;
        }

        // No migration applied: a missing or empty database, or another application's, without the table read below.
        var isNew = !(await db.Database.GetAppliedMigrationsAsync()).Any();
        // The seeder's first actor; restoring another backup with --restore-from replaces it, so that needs a newly seeded database.
        var first = isNew ? null : await db.Actors.OrderBy(a => a.Id).Select(a => new { a.FirstName, a.LastName }).FirstOrDefaultAsync();
        return first is { FirstName: "Name0", LastName: "Family0" }
            ? null
            : "This database wasn't filled by the benchmark's --seed, so it may be a real library. Nothing was changed. Use --seed on a new, empty database.";
    }
}
