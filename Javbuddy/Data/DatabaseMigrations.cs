using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace Javbuddy.Data;

/// <summary>Brings the app's database up to this build's schema at startup, and the check shared with backups that a
/// database wasn't migrated by a newer build than this one (EF Core's <c>Migrate</c> silently ignores applied migrations
/// it doesn't know, so an older build would otherwise run against a newer schema).</summary>
public static class DatabaseMigrations
{
    /// <summary>The migrations <paramref name="database"/> has applied that this build doesn't know, in the order they were
    /// applied: empty unless the database was migrated by a newer version of Javbuddy. Checks against the migrations of
    /// the context's own provider.</summary>
    public static async Task<IReadOnlyList<string>> FindUnknownAppliedAsync(DatabaseFacade database, CancellationToken ct = default)
    {
        var known = database.GetMigrations().ToHashSet(StringComparer.Ordinal);
        var applied = await database.GetAppliedMigrationsAsync(ct);
        return [.. applied.Where(m => !known.Contains(m))];
    }

    /// <summary>Why the app won't start on a database migrated by a newer build, naming the migrations it doesn't know.</summary>
    public static string NewerDatabaseMessage(IReadOnlyList<string> unknownMigrations) =>
        "The database was made by a newer version of Javbuddy than this one (it has migrations this version doesn't know: "
        + string.Join(", ", unknownMigrations)
        + "). Javbuddy doesn't support downgrading: update Javbuddy to at least the version that last ran on this "
        + "database, or restore a backup made by this version (see \"Upgrading\" in docs/getting-started.md).";

    /// <summary>Applies this build's pending migrations, unless the database was migrated by a newer build: then logs why
    /// and returns false without touching the database, and the app must not start.</summary>
    public static async Task<bool> MigrateAtStartupAsync(DatabaseFacade database, ILogger logger, CancellationToken ct = default)
    {
        var unknown = await FindUnknownAppliedAsync(database, ct);
        if (unknown.Count > 0)
        {
            logger.LogCritical("Refusing to start. {Reason}", NewerDatabaseMessage(unknown));
            return false;
        }

        // Anything that must happen before the schema changes (such as a backup) goes here, once the database is known
        // to be one this build can upgrade.
        await database.MigrateAsync(ct);
        return true;
    }
}
