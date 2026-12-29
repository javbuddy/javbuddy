using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Javbuddy.Data;

/// <summary>Tells a duplicate-key or foreign-key failure from the other constraint errors (NOT NULL, CHECK) on either
/// provider. SQLite reports all of them as primary error code 19, so only its extended code tells them apart.</summary>
public static class DbConstraintErrors
{
    private const int SqliteConstraintPrimaryKey = 1555; // SQLITE_CONSTRAINT_PRIMARYKEY: a duplicate composite key, e.g. MovieTag (MovieId, TagId)
    private const int SqliteConstraintUnique = 2067;     // SQLITE_CONSTRAINT_UNIQUE: a duplicate in a unique index, e.g. Actor (FirstName, LastName)
    private const int SqliteConstraintForeignKey = 787;  // SQLITE_CONSTRAINT_FOREIGNKEY

    /// <summary>True when the save failed because a row with the same primary key or unique index value already exists.</summary>
    public static bool IsDuplicateKey(DbUpdateException ex) => ex.InnerException switch
    {
        SqliteException sqlite => sqlite.SqliteExtendedErrorCode is SqliteConstraintPrimaryKey or SqliteConstraintUnique,
        PostgresException postgres => postgres.SqlState == PostgresErrorCodes.UniqueViolation,
        _ => false,
    };

    /// <summary>True when the save failed because a row it refers to doesn't exist (any more).</summary>
    public static bool IsMissingReference(DbUpdateException ex) => ex.InnerException switch
    {
        SqliteException sqlite => sqlite.SqliteExtendedErrorCode == SqliteConstraintForeignKey,
        PostgresException postgres => postgres.SqlState == PostgresErrorCodes.ForeignKeyViolation,
        _ => false,
    };
}
